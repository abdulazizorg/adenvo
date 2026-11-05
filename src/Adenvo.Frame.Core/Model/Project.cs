using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Adenvo.Frame.Core.Time;

namespace Adenvo.Frame.Core.Model;

/// <summary>
/// The whole editable document. Immutable: every edit produces a new instance, which keeps
/// undo/redo, dry runs and atomic transactions simple and safe to share across threads.
/// </summary>
public sealed record Project
{
    public int SchemaVersion { get; init; } = ProjectSchema.CurrentVersion;
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Monotonic edit counter. Every applied transaction, undo or redo increments it.</summary>
    public long Revision { get; init; }
    public ImmutableList<MediaAsset> Media { get; init; } = [];
    public ImmutableList<Sequence> Sequences { get; init; } = [];
    public required string ActiveSequenceId { get; init; }

    public Sequence ActiveSequence => Sequences.First(s => s.Id == ActiveSequenceId);

    public MediaAsset? FindMedia(string id) => Media.Find(m => m.Id == id);

    public static Project CreateNew(string name, SequenceSettings? settings = null)
    {
        settings ??= SequenceSettings.Default;
        var seq = new Sequence
        {
            Id = Ids.New("seq"),
            Name = "Sequence 1",
            Width = settings.Width,
            Height = settings.Height,
            FrameRate = settings.FrameRate,
            SampleRate = settings.SampleRate,
            Tracks =
            [
                new Track { Id = Ids.New("trk"), Kind = TrackKind.Video, Name = "V1" },
                new Track { Id = Ids.New("trk"), Kind = TrackKind.Audio, Name = "A1" },
            ],
        };
        return new Project { Id = Ids.New("prj"), Name = name, Sequences = [seq], ActiveSequenceId = seq.Id };
    }
}

public sealed record SequenceSettings(int Width, int Height, Rational FrameRate, int SampleRate)
{
    public static readonly SequenceSettings Default = new(1920, 1080, new Rational(30, 1), 48000);
}

[JsonConverter(typeof(JsonStringEnumConverter<MediaKind>))]
public enum MediaKind { Video, Audio, Image }

[JsonConverter(typeof(JsonStringEnumConverter<TrackKind>))]
public enum TrackKind { Video, Audio }

public sealed record MediaAsset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Absolute path of the original file. Originals are never modified.</summary>
    public required string Path { get; init; }
    /// <summary>Path relative to the project file, used to re-find media when a project folder moves.</summary>
    public string? RelativePath { get; init; }
    public required MediaKind Kind { get; init; }
    /// <summary>Exact container/stream duration in seconds. Zero for still images.</summary>
    public Rational Duration { get; init; }
    public VideoInfo? Video { get; init; }
    public AudioInfo? Audio { get; init; }
    public long FileSize { get; init; }
    public string? Container { get; init; }

    [JsonIgnore] public bool HasVideo => Video is not null;
    [JsonIgnore] public bool HasAudio => Audio is not null;
    [JsonIgnore] public bool IsStill => Kind == MediaKind.Image;
}

public sealed record VideoInfo
{
    public int Width { get; init; }
    public int Height { get; init; }
    public Rational FrameRate { get; init; }
    public Rational PixelAspect { get; init; } = new(1, 1);
    public string Codec { get; init; } = "";
    public string? PixelFormat { get; init; }
    public string? ColorSpace { get; init; }
    public long? FrameCount { get; init; }
    public int Rotation { get; init; }
}

public sealed record AudioInfo
{
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public string Codec { get; init; } = "";
}

public sealed record Sequence
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public Rational FrameRate { get; init; }
    public int SampleRate { get; init; }
    /// <summary>Video tracks are composited bottom-up in list order; audio tracks are mixed.</summary>
    public ImmutableList<Track> Tracks { get; init; } = [];

    /// <summary>Frame after the last clip, i.e. the sequence length in frames.</summary>
    [JsonIgnore]
    public long Duration => Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();

    public Track? FindTrack(string id) => Tracks.Find(t => t.Id == id);

    public (Track Track, Clip Clip)? FindClip(string clipId)
    {
        foreach (var t in Tracks)
        {
            var c = t.Clips.Find(x => x.Id == clipId);
            if (c is not null) return (t, c);
        }
        return null;
    }
}

public static class TrackRules
{
    /// <summary>Whether a track contributes to playback/export: not muted (hidden), and solo when any track of its kind is solo.</summary>
    public static bool Plays(this Sequence seq, Track track) =>
        !track.Muted && (track.Solo || !seq.Tracks.Any(t => t.Kind == track.Kind && t.Solo));
}

public sealed record Track
{
    public required string Id { get; init; }
    public required TrackKind Kind { get; init; }
    public required string Name { get; init; }
    public bool Muted { get; init; }
    public bool Locked { get; init; }
    /// <summary>Solo: when any track of the same kind is solo, only solo tracks of that kind play (are seen / heard).</summary>
    public bool Solo { get; init; }
    /// <summary>Audio track volume in dB (track mixer fader), added to every clip's gain. -60..+12.</summary>
    public double VolumeDb { get; init; }
    public const double MinVolumeDb = -60, MaxVolumeDb = 12;
    /// <summary>Kept sorted by Start; never overlapping (validated).</summary>
    public ImmutableList<Clip> Clips { get; init; } = [];
    /// <summary>Video transitions between or at the edges of this track's clips.</summary>
    public ImmutableList<Transition> Transitions { get; init; } = [];
}

public sealed record Clip
{
    public required string Id { get; init; }
    public required string MediaId { get; init; }
    /// <summary>First sequence frame the clip occupies.</summary>
    public long Start { get; init; }
    /// <summary>Number of sequence frames (&gt;= 1).</summary>
    public long Length { get; init; }
    /// <summary>Source offset expressed in sequence frames (source time = SourceIn / sequence fps).</summary>
    public long SourceIn { get; init; }
    /// <summary>Clips sharing a LinkId (e.g. a video and its audio) move, trim, split and delete together.</summary>
    public string? LinkId { get; init; }
    /// <summary>Audio gain in dB applied to this clip (audio tracks only).</summary>
    public double GainDb { get; init; }
    /// <summary>Position, scale, rotation and opacity (video tracks only). Animatable.</summary>
    public ClipTransform Transform { get; init; } = ClipTransform.Identity;
    /// <summary>Set for title (text) clips, which have no media: MediaId is empty and there is no source range.</summary>
    public TitleContent? Title { get; init; }
    [JsonIgnore] public bool IsTitle => Title is not null;
    /// <summary>Alpha masks, combined top to bottom and applied after the effect stack (video tracks only).</summary>
    public ImmutableList<Mask> Masks { get; init; } = [];
    /// <summary>Ordered effect stack, applied first to last before the transform (video tracks only).</summary>
    public ImmutableList<Effect> Effects { get; init; } = [];

    /// <summary>
    /// Playback speed (1 = normal, 0.5 = half speed / slow motion, 2 = double speed). One sequence frame of the clip
    /// shows source frame SourceIn + rel × Speed; audio is time-stretched with pitch kept. Older files: 1.
    /// </summary>
    public double Speed { get; init; } = 1;

    /// <summary>
    /// Speed ramp (time remapping): a multiplier on <see cref="Speed"/> over the clip, keyframed like any property
    /// (path "time.speed"). Constant 1 = no ramp. The clip keeps its length; it uses more or less source.
    /// </summary>
    public AnimatedValue SpeedRamp { get; init; } = new(1);

    [JsonIgnore] public long End => Start + Length;

    [JsonIgnore] public bool HasRamp => SpeedRamp.IsAnimated || Math.Abs(SpeedRamp.Value - 1) > 1e-9;

    /// <summary>Speed at clip-relative frame <paramref name="rel"/> (base speed × ramp).</summary>
    public double SpeedAt(double rel) => Speed * SpeedRamp.At(rel);

    /// <summary>Source frames (at the sequence rate) the clip consumes.</summary>
    [JsonIgnore] public long SourceLength => (long)Math.Ceiling(SourcePosition(Length) - 1e-9);

    /// <summary>Source frame (sequence-rate units) shown at clip-relative frame <paramref name="rel"/>.</summary>
    public long SourceFrameAt(long rel) => SourceIn + (long)Math.Floor(SourcePosition(rel) + 1e-9);

    /// <summary>Source frames consumed before clip-relative frame <paramref name="rel"/>: the sum of the per-frame speeds.</summary>
    public double SourcePosition(long rel)
    {
        if (!HasRamp) return rel * Speed;
        if (rel <= 0) return rel * SpeedAt(0);
        var table = RampTable.GetValue(this, c => new Lazy<double[]>(() => c.BuildRampTable())).Value;
        return rel < table.Length ? table[rel] : table[^1] + (rel - (table.Length - 1)) * SpeedAt(Length - 1);
    }

    private double[] BuildRampTable()
    {
        var t = new double[Length + 1];
        for (var i = 1; i <= Length; i++) t[i] = t[i - 1] + SpeedAt(i - 1);
        return t;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Clip, Lazy<double[]>> RampTable = new();

    public const double MinSpeed = 0.1, MaxSpeed = 10;
}
