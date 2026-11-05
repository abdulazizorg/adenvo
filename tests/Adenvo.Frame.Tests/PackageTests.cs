using System.Collections.Immutable;
using System.IO.Compression;
using Adenvo.Frame.Core;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Persistence;
using Adenvo.Frame.Core.Time;
using Adenvo.Frame.Media;
using Adenvo.Frame.Media.Render;

namespace Adenvo.Frame.Tests;

[Collection("media")]
public class PackageTests(MediaFixture fx)
{
    private async Task<EditEngine> EditedProject(string mediaCopyDir)
    {
        // Work on copies so the test can delete the "sender's" files afterwards.
        Directory.CreateDirectory(mediaCopyDir);
        var ramp = Path.Combine(mediaCopyDir, "ramp.mp4");
        var still = Path.Combine(mediaCopyDir, "still.png");
        File.Copy(fx.Ramp, ramp);
        File.Copy(fx.Still, still);
        var e = new EditEngine(Project.CreateNew("Share me", new SequenceSettings(320, 240, new Rational(30, 1), 48000)));
        var probe = new MediaProbe(fx.Tools);
        var a = await probe.ProbeAsync(ramp);
        var b = await probe.ProbeAsync(still);
        Assert.True(e.Execute("Import", new AddMedia(a), new AddMedia(b)).Success);
        var seq = e.Project.ActiveSequence;
        var clip = e.Execute("Place", new PlaceMedia(seq.Id, a.Id, 0, seq.Tracks[0].Id, seq.Tracks[1].Id, Length: 30)).CreatedIds[0];
        Assert.True(e.Execute("Still", new PlaceMedia(seq.Id, b.Id, 30, seq.Tracks[0].Id, Length: 30)).Success);
        var fxId = e.Execute("Blur", new AddEffect(clip, "gaussian_blur")).CreatedIds[0];
        var titleTrack = AddVideoTrack(e);
        Assert.True(e.Execute("Look", new SetKeyframe(clip, $"effect.{fxId}.radius", 0, 0), new SetKeyframe(clip, $"effect.{fxId}.radius", 29, 20),
            new AddTitle(seq.Id, titleTrack, 0, 30)).Success);
        return e;
    }

    private static string AddVideoTrack(EditEngine e)
    {
        Assert.True(e.Execute("Track", new AddTrack(e.Project.ActiveSequence.Id, TrackKind.Video)).Success);
        return e.Project.ActiveSequence.Tracks.Last(t => t.Kind == TrackKind.Video).Id;
    }

    [Fact]
    public async Task Package_carries_the_whole_edit_and_media_to_another_machine()
    {
        using var dir = new TempDir();
        var e = await EditedProject(dir.File("sender"));
        var package = dir.File("Share me" + ProjectPackage.FileExtension);
        var result = ProjectPackage.Pack(e.Project, package);
        Assert.Equal(2, result.MediaCount);
        Assert.True(result.Bytes > new FileInfo(fx.Ramp).Length);

        // The sender's originals disappear: the receiver only has the .adenvo file.
        Directory.Delete(dir.File("sender"), recursive: true);
        var folder = ProjectPackage.DefaultUnpackFolder(package);
        var projectPath = ProjectPackage.Unpack(package, folder);
        var loaded = ProjectStore.Load(projectPath);
        Assert.Empty(loaded.MissingMediaIds);
        Assert.All(loaded.Project.Media, m => Assert.StartsWith(folder, m.Path));
        Assert.Equal(Normalize(e.Project), Normalize(loaded.Project));

        // The unpacked project renders exactly like the original.
        var r = new FrameRenderer(fx.Tools);
        var before = await r.RenderAsync(e.Project with { Media = loaded.Project.Media }, e.Project.ActiveSequence, 15, 160, 120);
        var after = await r.RenderAsync(loaded.Project, loaded.Project.ActiveSequence, 15, 160, 120);
        Assert.Equal(before.Rgba, after.Rgba);

        // Unpacking again goes to a new folder, never over the first one.
        Assert.NotEqual(folder, ProjectPackage.DefaultUnpackFolder(package));
        Assert.Throws<PackageException>(() => ProjectPackage.Unpack(package, folder));
    }

    // Media paths differ by machine; everything else must match.
    private static string Normalize(Project p) => ProjectSchema.Serialize(p with { Media = p.Media.Select(m => m with { Path = "", RelativePath = null }).ToImmutableList() });

    [Fact]
    public async Task Damaged_or_hostile_packages_are_rejected_and_leave_nothing_behind()
    {
        using var dir = new TempDir();
        var e = await EditedProject(dir.File("src"));
        var good = dir.File("good.adenvo");
        ProjectPackage.Pack(e.Project, good);

        // Flip bytes inside a media file: checksum fails.
        var tampered = dir.File("tampered.adenvo");
        File.Copy(good, tampered);
        using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
        {
            var entry = zip.Entries.First(x => x.FullName.EndsWith(".png"));
            var bytes = new byte[entry.Length];
            using (var s = entry.Open()) s.ReadExactly(bytes);
            bytes[^10] ^= 0xFF;
            using (var s = entry.Open()) { s.SetLength(0); s.Write(bytes); }
        }
        var target = dir.File("out1");
        var ex = Assert.Throws<PackageException>(() => ProjectPackage.Unpack(tampered, target));
        Assert.Contains("checksum", ex.Message);
        Assert.False(Directory.Exists(target));

        // An extra file trying to escape the folder.
        var hostile = dir.File("hostile.adenvo");
        File.Copy(good, hostile);
        using (var zip = ZipFile.Open(hostile, ZipArchiveMode.Update))
            using (var w = new StreamWriter(zip.CreateEntry("../evil.txt").Open())) w.Write("x");
        Assert.Throws<PackageException>(() => ProjectPackage.Unpack(hostile, dir.File("out2")));
        Assert.False(File.Exists(dir.File("evil.txt")));

        // Not an archive at all.
        var text = dir.File("plain.adenvo");
        File.WriteAllText(text, "hello");
        Assert.Throws<PackageException>(() => ProjectPackage.Unpack(text, dir.File("out3")));

        // Offline media cannot be packaged.
        var offline = e.Project with { Media = e.Project.Media.Select(m => m with { Path = dir.File("gone.mp4") }).ToImmutableList() };
        Assert.Throws<PackageException>(() => ProjectPackage.Pack(offline, dir.File("x.adenvo")));
        Assert.False(File.Exists(dir.File("x.adenvo")));
    }
}
