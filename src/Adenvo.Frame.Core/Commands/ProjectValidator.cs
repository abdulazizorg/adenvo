using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;
using static Adenvo.Frame.Core.Commands.ErrorCodes;

namespace Adenvo.Frame.Core.Commands;

public static class MediaRules
{
    /// <summary>Number of whole sequence frames the source can supply. Stills are unlimited.</summary>
    public static long MaxSourceFrames(MediaAsset m, Rational sequenceFps) =>
        m.IsStill ? long.MaxValue : (m.Duration * sequenceFps).Floor();

    public static void Validate(MediaAsset a)
    {
        if (!Ids.IsWellFormed(a.Id)) throw new EditException(InvalidArgument, $"Malformed media id '{a.Id}'.", a.Id);
        if (string.IsNullOrWhiteSpace(a.Name)) throw new EditException(InvalidArgument, "Media name is required.", a.Id);
        if (string.IsNullOrWhiteSpace(a.Path) || !System.IO.Path.IsPathFullyQualified(a.Path))
            throw new EditException(InvalidArgument, "Media path must be absolute.", a.Id);
        switch (a.Kind)
        {
            case MediaKind.Video when a.Video is null:
                throw new EditException(InvalidArgument, "Video media needs a video stream.", a.Id);
            case MediaKind.Audio when a.Audio is null || a.Video is not null:
                throw new EditException(InvalidArgument, "Audio media needs an audio stream and no picture.", a.Id);
            case MediaKind.Image when a.Video is null || a.Audio is not null:
                throw new EditException(InvalidArgument, "Image media needs a single picture and no audio.", a.Id);
        }
        if (a.Kind != MediaKind.Image && !a.Duration.IsPositive)
            throw new EditException(InvalidArgument, "Media duration must be positive.", a.Id);
        if (a.Video is { } v && (v.Width < 1 || v.Height < 1 || v.Width > 16384 || v.Height > 16384))
            throw new EditException(InvalidArgument, $"Unsupported picture size {v.Width}x{v.Height}.", a.Id);
        if (a.Audio is { } au && (au.SampleRate < 1000 || au.SampleRate > 768000 || au.Channels < 1 || au.Channels > 64))
            throw new EditException(InvalidArgument, "Unsupported audio format.", a.Id);
    }
}

/// <summary>Whole-project invariants, checked after every transaction and after loading a file.</summary>
public static class ProjectValidator
{
    private static readonly int[] SampleRates = [8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000];

    public static List<EditError> Validate(Project p)
    {
        var errors = new List<EditError>();
        void Err(string code, string msg, string? id = null) => errors.Add(new EditError(code, msg, id));

        if (p.SchemaVersion != ProjectSchema.CurrentVersion) Err(InvalidProject, $"Schema version {p.SchemaVersion} is not {ProjectSchema.CurrentVersion}.");
        if (string.IsNullOrWhiteSpace(p.Name)) Err(InvalidProject, "Project name is empty.");

        var seen = new HashSet<string>();
        void Id(string? id, string what)
        {
            if (!Ids.IsWellFormed(id)) Err(InvalidProject, $"Malformed {what} id '{id}'.", id);
            else if (!seen.Add(id!)) Err(DuplicateId, $"Duplicate id '{id}'.", id);
        }

        Id(p.Id, "project");
        var media = new Dictionary<string, MediaAsset>();
        foreach (var m in p.Media)
        {
            Id(m.Id, "media");
            try { MediaRules.Validate(m); } catch (EditException e) { errors.Add(e.ToError()); }
            media.TryAdd(m.Id, m);
        }
        if (p.Sequences.Count == 0) Err(InvalidProject, "Project has no sequence.");
        if (p.Sequences.All(s => s.Id != p.ActiveSequenceId)) Err(InvalidProject, "Active sequence does not exist.");

        foreach (var s in p.Sequences)
        {
            Id(s.Id, "sequence");
            if (s.Width < 16 || s.Height < 16 || s.Width > 8192 || s.Height > 8192 || s.Width % 2 != 0 || s.Height % 2 != 0)
                Err(InvalidProject, $"Sequence size {s.Width}x{s.Height} must be even and 16..8192.", s.Id);
            if (!s.FrameRate.IsPositive || s.FrameRate > Rational.FromInt(240))
                Err(InvalidProject, $"Sequence frame rate {s.FrameRate} is outside 0..240.", s.Id);
            if (!SampleRates.Contains(s.SampleRate)) Err(InvalidProject, $"Unsupported sequence sample rate {s.SampleRate}.", s.Id);

            foreach (var t in s.Tracks)
            {
                Id(t.Id, "track");
                if (!(t.VolumeDb is >= Track.MinVolumeDb and <= Track.MaxVolumeDb) || t.Kind == TrackKind.Video && t.VolumeDb != 0)
                    Err(InvalidProject, $"Track '{t.Name}' volume must be {Track.MinVolumeDb}..+{Track.MaxVolumeDb} dB (audio tracks only).", t.Id);
                if (t.Transitions is null) { Err(InvalidProject, $"Track '{t.Name}' has no transition list.", t.Id); continue; }
                foreach (var tr in t.Transitions)
                {
                    Id(tr.Id, "transition");
                    if (t.Kind != TrackKind.Video) Err(KindMismatch, $"Transition '{tr.Id}' is on an audio track.", tr.Id);
                    else if (Effects.TransitionRules.TrySpan(p, t, tr, out _) is { } problem) Err(InvalidProject, $"Transition '{tr.Id}': {problem}", tr.Id);
                }
                Clip? prev = null;
                foreach (var c in t.Clips.OrderBy(c => c.Start))
                {
                    Id(c.Id, "clip");
                    if (c.Length < 1) Err(InvalidProject, "Clip length must be >= 1 frame.", c.Id);
                    if (c.Start < 0 || c.SourceIn < 0) Err(InvalidProject, "Clip start and source in must be >= 0.", c.Id);
                    if (prev is not null && c.Start < prev.End) Err(Overlap, $"Clip '{c.Id}' overlaps '{prev.Id}' on track '{t.Name}'.", c.Id);
                    prev = c;
                    if (c.Title is { } title)
                    {
                        if (t.Kind != TrackKind.Video) Err(KindMismatch, $"Title clip '{c.Id}' is not on a video track.", c.Id);
                        if (!string.IsNullOrEmpty(c.MediaId) || c.SourceIn != 0 || c.LinkId is not null) Err(InvalidProject, $"Title clip '{c.Id}' cannot reference media.", c.Id);
                        if (title.Problem() is { } problem) Err(InvalidProject, problem, c.Id);
                        ValidateVisual(c, t.Kind, Err);
                        continue;
                    }
                    if (!media.TryGetValue(c.MediaId, out var m)) { Err(NotFound, $"Clip '{c.Id}' references missing media '{c.MediaId}'.", c.Id); continue; }
                    if (t.Kind == TrackKind.Video && !m.HasVideo) Err(KindMismatch, $"Clip '{c.Id}' on a video track has no picture.", c.Id);
                    if (t.Kind == TrackKind.Audio && !m.HasAudio) Err(KindMismatch, $"Clip '{c.Id}' on an audio track has no audio.", c.Id);
                    if (!(c.Speed >= Clip.MinSpeed && c.Speed <= Clip.MaxSpeed)) Err(InvalidProject, $"Clip '{c.Id}' speed must be {Clip.MinSpeed}..{Clip.MaxSpeed}.", c.Id);
                    if (!m.IsStill && c.SourceIn + c.SourceLength > MediaRules.MaxSourceFrames(m, s.FrameRate))
                        Err(OutOfSourceRange, $"Clip '{c.Id}' reads past the end of '{m.Name}'.", c.Id);
                    ValidateVisual(c, t.Kind, Err);
                    if (c.GainDb < CommandApplier.MinGainDb || c.GainDb > CommandApplier.MaxGainDb || double.IsNaN(c.GainDb))
                        Err(InvalidProject, "Gain is out of range.", c.Id);
                }
            }
        }
        return errors;
    }

    /// <summary>Effect types, parameter names and every constant/key value must be known and in range (project files are untrusted).</summary>
    private static void ValidateVisual(Clip c, TrackKind kind, Action<string, string, string?> err)
    {
        if (kind == TrackKind.Audio && (c.Effects is { Count: > 0 } || c.Transform is not null && !IsIdentity(c.Transform)))
            err(ErrorCodes.InvalidProject, "Audio clips cannot have video effects or transforms.", c.Id);
        void Check(Effects.ParamDef def, AnimatedValue? v, string what)
        {
            if (v is null) { err(ErrorCodes.InvalidProject, $"{what} is missing.", c.Id); return; }
            foreach (var x in v.Keys.Select(k => k.Value).Append(v.Value))
                if (double.IsNaN(x) || x < def.Min || x > def.Max) err(ErrorCodes.InvalidProject, $"{what} value {x} is outside {def.Min}..{def.Max}.", c.Id);
            if (v.Keys.Select(k => k.Frame).Distinct().Count() != v.Keys.Count || !v.Keys.Select(k => k.Frame).SequenceEqual(v.Keys.Select(k => k.Frame).Order()))
                err(ErrorCodes.InvalidProject, $"{what} keyframes must be sorted and unique.", c.Id);
            if (v.Keys.Count > 10_000) err(ErrorCodes.InvalidProject, $"{what} has too many keyframes.", c.Id);
        }
        Check(Effects.EffectCatalog.SpeedRampDef, c.SpeedRamp, "Speed ramp");
        var tr = c.Transform;
        if (tr is null) { err(ErrorCodes.InvalidProject, "Transform is missing.", c.Id); return; }
        var defs = Effects.EffectCatalog.TransformParams.ToDictionary(d => d.Name);
        foreach (var name in ClipTransform.Names)
        {
            if (tr.Get(name) is null) { err(ErrorCodes.InvalidProject, $"Transform property {name} is missing.", c.Id); continue; }
            Check(defs[name], tr.Get(name), defs[name].Label);
        }
        if (c.Masks is null) { err(ErrorCodes.InvalidProject, "Masks list is missing.", c.Id); return; }
        if (c.Masks.Count > 16) err(ErrorCodes.InvalidProject, "Too many masks on one clip.", c.Id);
        if (kind == TrackKind.Audio && c.Masks.Count > 0) err(ErrorCodes.InvalidProject, "Audio clips cannot have masks.", c.Id);
        var maskDefs = Effects.EffectCatalog.MaskParams.ToDictionary(d => d.Name);
        foreach (var m in c.Masks)
        {
            if (string.IsNullOrEmpty(m.Id)) err(ErrorCodes.InvalidProject, "Mask id is empty.", c.Id);
            if (m.Shape == MaskShape.Path)
            {
                if (m.Points is not { Count: >= Mask.MinPathPoints and <= Mask.MaxPathPoints }) err(ErrorCodes.InvalidProject, $"Path mask '{m.Id}' needs {Mask.MinPathPoints}–{Mask.MaxPathPoints} points.", c.Id);
                else if (m.Points.Select(pt => pt is null ? "Missing path point." : pt.Problem()).FirstOrDefault(x => x is not null) is { } problem) err(ErrorCodes.InvalidProject, $"Path mask '{m.Id}': {problem}", c.Id);
            }
            foreach (var (name, value) in m.Params)
            {
                if (maskDefs.TryGetValue(name, out var md)) Check(md, value, $"Mask {md.Label}");
                else err(ErrorCodes.InvalidProject, $"Masks have no parameter '{name}'.", c.Id);
            }
        }
        if (c.Effects is null) { err(ErrorCodes.InvalidProject, "Effects list is missing.", c.Id); return; }
        if (c.Effects.Count > 32) err(ErrorCodes.InvalidProject, "Too many effects on one clip.", c.Id);
        var ids = new HashSet<string>();
        foreach (var fx in c.Effects)
        {
            if (string.IsNullOrEmpty(fx.Id) || !ids.Add(fx.Id)) err(ErrorCodes.DuplicateId, $"Effect id '{fx.Id}' is empty or duplicated.", c.Id);
            var def = Effects.EffectCatalog.Find(fx.Type);
            if (def is null) { err(ErrorCodes.InvalidProject, $"Unknown effect type '{fx.Type}'.", c.Id); continue; }
            foreach (var (name, value) in fx.Params)
            {
                var pd = def.Param(name);
                if (pd is null) err(ErrorCodes.InvalidProject, $"Effect '{fx.Type}' has no parameter '{name}'.", c.Id);
                else Check(pd, value, $"{def.Label} {pd.Label}");
            }
        }
    }

    private static bool IsIdentity(ClipTransform t) =>
        ClipTransform.Names.All(n => t.Get(n) is { IsAnimated: false } v && v.Value == ClipTransform.Identity.Get(n).Value);
}