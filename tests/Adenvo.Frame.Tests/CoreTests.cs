using System.Text.Json;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;

namespace Adenvo.Frame.Tests;

public class RationalTests
{
    [Fact]
    public void Arithmetic_is_exact_and_reduced()
    {
        var ntsc = new Rational(30000, 1001);
        Assert.Equal(new Rational(1001, 30000), Rational.FromInt(1) / ntsc);
        Assert.Equal(new Rational(1, 2), new Rational(2, 4));
        Assert.Equal(new Rational(-1, 3), new Rational(1, -3));
        Assert.Equal(3, new Rational(7, 2).Round() - 1);
        Assert.Equal(-2, new Rational(-3, 2).Floor());
        Assert.Equal(-1, new Rational(-3, 2).Ceiling());
    }

    [Theory]
    [InlineData("30000/1001", 30000, 1001)]
    [InlineData("25", 25, 1)]
    [InlineData("12.345000", 2469, 200)]
    public void Parses(string text, long num, long den)
    {
        Assert.True(Rational.TryParse(text, out var r));
        Assert.Equal(new Rational(num, den), r);
    }

    [Theory]
    [InlineData("0/0")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1/2/3")]
    public void Rejects_bad_text(string text) => Assert.False(Rational.TryParse(text, out _));

    [Fact]
    public void Json_round_trip()
    {
        var json = JsonSerializer.Serialize(new Rational(24000, 1001));
        Assert.Equal("\"24000/1001\"", json);
        Assert.Equal(new Rational(24000, 1001), JsonSerializer.Deserialize<Rational>(json));
    }
}

public class TimebaseTests
{
    [Fact]
    public void Sample_positions_are_exact_over_long_ntsc_ranges()
    {
        var fps = new Rational(30000, 1001);
        // One hour of 29.97 fps = 107892 frames (rounded); total samples must equal floor(frames * 48000 * 1001 / 30000).
        const long frames = 107892;
        long sum = 0;
        for (long f = 0; f < frames; f += 1000)
            sum += Timebase.SampleCount(f, Math.Min(f + 1000, frames), fps, 48000);
        Assert.Equal(frames * 48000 * 1001 / 30000, sum);
    }

    [Fact]
    public void Timecode_round_trips()
    {
        var fps = new Rational(25, 1);
        var tc = Timebase.ToTimecode(90061, fps);
        Assert.Equal("01:00:02:11", tc);
        Assert.True(Timebase.TryParseTimecode(tc, fps, out var back));
        Assert.Equal(90061, back);
        Assert.False(Timebase.TryParseTimecode("00:00:00:25", fps, out _));
    }
}

public class EngineTests
{
    internal static MediaAsset VideoAsset(double seconds = 10, string? path = null) => new()
    {
        Id = Ids.New("med"),
        Name = "clip.mp4",
        Path = path ?? Path.Combine(Path.GetTempPath(), "clip.mp4"),
        Kind = MediaKind.Video,
        Duration = Rational.FromDecimal((decimal)seconds),
        Video = new VideoInfo { Width = 1920, Height = 1080, FrameRate = new Rational(30, 1), Codec = "h264" },
        Audio = new AudioInfo { SampleRate = 48000, Channels = 2, Codec = "aac" },
    };

    internal static (EditEngine Engine, Sequence Seq, Track V1, Track A1, MediaAsset Media) Setup()
    {
        var p = Project.CreateNew("Test");
        var engine = new EditEngine(p);
        var media = VideoAsset();
        Assert.True(engine.Execute("Import", new AddMedia(media)).Success);
        var seq = engine.Project.ActiveSequence;
        return (engine, seq, seq.Tracks[0], seq.Tracks[1], media);
    }

    private static Clip Clip(EditEngine e, string id) => e.Project.ActiveSequence.FindClip(id)!.Value.Clip;

    [Fact]
    public void Place_creates_linked_pair_and_undo_redo_restores()
    {
        var (e, seq, v1, a1, m) = Setup();
        var r = e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 0, v1.Id, a1.Id));
        Assert.True(r.Success, r.ErrorSummary);
        Assert.Equal(2, r.CreatedIds.Count);
        var v = Clip(e, r.CreatedIds[0]);
        var a = Clip(e, r.CreatedIds[1]);
        Assert.Equal(300, v.Length);
        Assert.NotNull(v.LinkId);
        Assert.Equal(v.LinkId, a.LinkId);

        var before = e.Project;
        Assert.True(e.Execute("Move", new MoveClip(v.Id, 30)).Success);
        Assert.Equal(30, Clip(e, a.Id).Start); // linked partner moved too
        Assert.True(e.Undo().Success);
        Assert.Equal(before.Sequences, e.Project.Sequences);
        Assert.True(e.Redo().Success);
        Assert.Equal(30, Clip(e, v.Id).Start);
        Assert.True(e.Project.Revision > before.Revision);
    }

    [Fact]
    public void Split_trim_and_ripple_delete_keep_sync()
    {
        var (e, seq, v1, a1, m) = Setup();
        var placed = e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 0, v1.Id, a1.Id));
        var vId = placed.CreatedIds[0];
        var split = e.Execute("Split", new SplitClip(vId, 100));
        Assert.True(split.Success, split.ErrorSummary);
        Assert.Equal(2, split.CreatedIds.Count);
        var rightV = Clip(e, split.CreatedIds[0]);
        Assert.Equal(100, rightV.SourceIn);
        Assert.Equal(200, rightV.Length);

        Assert.True(e.Execute("Trim", new TrimClip(rightV.Id, TrimEdge.Start, 130)).Success);
        var trimmed = Clip(e, rightV.Id);
        Assert.Equal((130L, 170L, 130L), (trimmed.Start, trimmed.Length, trimmed.SourceIn));

        // Ripple-delete the left pair: everything after shifts left by 100 on both tracks.
        var del = e.Execute("Delete", new DeleteClip(vId, Ripple: true));
        Assert.True(del.Success, del.ErrorSummary);
        var tracks = e.Project.ActiveSequence.Tracks;
        Assert.All(tracks, t => Assert.Single(t.Clips));
        Assert.All(tracks, t => Assert.Equal(30, t.Clips[0].Start));
    }

    [Fact]
    public void Transactions_are_atomic()
    {
        var (e, seq, v1, a1, m) = Setup();
        var rev = e.Revision;
        var before = e.Project;
        var r = e.Execute(EditRequest.Of("Bad batch",
            new PlaceMedia(seq.Id, m.Id, 0, v1.Id, a1.Id),
            new SplitClip("clp_000000000000", 10)));
        Assert.False(r.Success);
        Assert.Equal(ErrorCodes.NotFound, r.Errors[0].Code);
        Assert.Equal(1, r.Errors[0].CommandIndex);
        Assert.Same(before, e.Project);
        Assert.Equal(rev, e.Revision);
    }

    [Fact]
    public void Stale_revision_and_dry_run()
    {
        var (e, seq, v1, _, m) = Setup();
        var stale = e.Execute(new EditRequest { Label = "x", ExpectedRevision = e.Revision - 1, Commands = [new PlaceMedia(seq.Id, m.Id, 0, v1.Id)] });
        Assert.Equal(ErrorCodes.StaleRevision, stale.Errors.Single().Code);

        var before = e.Project;
        var dry = e.Execute(new EditRequest { Label = "x", DryRun = true, ExpectedRevision = e.Revision, Commands = [new PlaceMedia(seq.Id, m.Id, 0, v1.Id)] });
        Assert.True(dry.Success);
        Assert.Single(dry.Project!.ActiveSequence.Tracks[0].Clips);
        Assert.Same(before, e.Project);
        Assert.False(e.CanRedo);
    }

    [Fact]
    public void Overlap_lock_and_source_range_are_rejected()
    {
        var (e, seq, v1, a1, m) = Setup();
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 0, v1.Id, Length: 60)).Success);
        Assert.Equal(ErrorCodes.Overlap, e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 30, v1.Id)).Errors[0].Code);
        Assert.Equal(ErrorCodes.OutOfSourceRange, e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 100, v1.Id, SourceIn: 250, Length: 60)).Errors[0].Code);
        Assert.True(e.Execute("Lock", new SetTrackState(a1.Id, Locked: true)).Success);
        Assert.Equal(ErrorCodes.TrackLocked, e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 100, null, a1.Id)).Errors[0].Code);
        Assert.Equal(ErrorCodes.MediaInUse, e.Execute("Remove", new RemoveMedia(m.Id)).Errors[0].Code);
    }

    [Fact]
    public void Sequence_format_rules()
    {
        var (e, seq, v1, _, m) = Setup();
        Assert.True(e.Execute("Format", new SetSequenceFormat(seq.Id, 1080, 1920, new Rational(30000, 1001))).Success);
        Assert.Equal(ErrorCodes.InvalidProject, e.Execute("Odd", new SetSequenceFormat(seq.Id, Width: 1081)).Errors[0].Code);
        Assert.True(e.Execute("Place", new PlaceMedia(seq.Id, m.Id, 0, v1.Id)).Success);
        Assert.Equal(ErrorCodes.InvalidArgument, e.Execute("Rate", new SetSequenceFormat(seq.Id, FrameRate: new Rational(25, 1))).Errors[0].Code);
        Assert.True(e.Execute("Size", new SetSequenceFormat(seq.Id, 1920, 1080)).Success);
    }

    [Fact]
    public void Commands_serialize_with_type_discriminator()
    {
        EditCommand cmd = new TrimClip("clp_0123456789ab", TrimEdge.End, 42);
        var json = JsonSerializer.Serialize(cmd, ProjectSchema.JsonOptions);
        Assert.Contains("\"type\": \"clip.trim\"", json);
        var back = JsonSerializer.Deserialize<EditCommand>(json, ProjectSchema.JsonOptions);
        Assert.Equal(cmd, back);
    }
}
