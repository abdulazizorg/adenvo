using System.Text;

namespace Adenvo.Frame.Media.Audio;

/// <summary>An original sound effect synthesised by Adenvo Frame (no recordings, no third-party assets).</summary>
public sealed record SfxDef(string Id, string Name, string Category, string[] Tags, double Seconds, string Description)
{
    public const string License = "Original Adenvo Frame sound, synthesised in code. Free to use in any project, no attribution required.";
}

/// <summary>
/// Procedural sound-effect library. Every sound is generated deterministically from code (noise, oscillators,
/// envelopes and simple filters) at 48 kHz stereo and cached as a WAV file, so it can be previewed, measured
/// and imported like any other media.
/// </summary>
public static class SfxLibrary
{
    public const int Rate = 48000;

    public static readonly IReadOnlyList<SfxDef> All =
    [
        new("whoosh", "Whoosh", "Transitions", ["swish", "fast", "pass-by", "transition"], 1.0, "Filtered air sweep passing left to right."),
        new("whoosh_long", "Long Whoosh", "Transitions", ["swish", "slow", "transition"], 2.0, "Slow, wide whoosh."),
        new("swoosh_reverse", "Reverse Swoosh", "Transitions", ["reverse", "suck", "build"], 1.2, "Rising reversed swoosh that ends abruptly."),
        new("impact", "Impact", "Impacts", ["hit", "punch", "thud"], 1.2, "Short low thump with a noise crack."),
        new("cinematic_hit", "Cinematic Hit", "Impacts", ["trailer", "boom", "hit"], 3.0, "Deep boom with a long rumbling tail."),
        new("boom", "Sub Boom", "Impacts", ["sub", "bass", "drop"], 2.5, "Pitch-dropping sub-bass boom."),
        new("riser", "Riser", "Builds", ["tension", "build", "rise"], 4.0, "Noise and saw rising in pitch and brightness."),
        new("drop", "Drop", "Builds", ["fall", "down", "release"], 1.5, "Falling tone for a release moment."),
        new("ui_click", "UI Click", "Interface", ["click", "tap", "button"], 0.12, "Crisp interface click."),
        new("notification", "Notification", "Interface", ["chime", "ping", "alert"], 0.9, "Two-tone bell chime."),
        new("pop", "Pop", "Interface", ["bubble", "appear"], 0.25, "Soft pop for text or icons appearing."),
        new("glitch", "Glitch", "Digital", ["error", "digital", "stutter"], 0.8, "Bit-crushed stutters and noise bursts."),
        new("scifi_laser", "Sci-fi Laser", "Sci-fi", ["laser", "zap", "pew"], 0.5, "Fast downward pitch sweep."),
        new("scifi_drone", "Sci-fi Drone", "Sci-fi", ["space", "ambience", "hum"], 6.0, "Slowly beating detuned hum."),
        new("cartoon_boing", "Boing", "Cartoon", ["spring", "bounce", "funny"], 0.8, "Springy bounce with vibrato."),
        new("cartoon_slide", "Slide Whistle", "Cartoon", ["whistle", "slide", "funny"], 1.0, "Up-and-down slide whistle."),
        new("footsteps", "Footsteps", "Foley", ["walk", "steps"], 2.4, "Four soft footsteps."),
        new("mechanical_clank", "Clank", "Mechanical", ["metal", "clank", "machine"], 1.2, "Metallic hit with inharmonic ringing."),
        new("wind", "Wind", "Ambience", ["air", "outdoor", "gust"], 8.0, "Gusting low wind."),
        new("rain", "Rain", "Ambience", ["weather", "drops", "storm"], 8.0, "Steady rain with droplets."),
        new("thunder", "Thunder", "Ambience", ["storm", "rumble"], 5.0, "Distant thunder crack and rumble."),
        new("ocean", "Ocean Waves", "Ambience", ["sea", "waves", "water"], 10.0, "Slow swelling surf."),
        new("fire", "Fire", "Ambience", ["crackle", "campfire", "burn"], 6.0, "Crackling fire bed."),
        new("water_drip", "Water Drip", "Foley", ["drop", "drip", "water"], 1.5, "Three resonant drips."),
        new("horror_drone", "Horror Drone", "Horror", ["dark", "tension", "scary"], 8.0, "Dark dissonant drone."),
        new("heartbeat", "Heartbeat", "Horror", ["pulse", "tension"], 3.0, "Two-beat heartbeat, twice."),
        new("vehicle_pass", "Vehicle Pass-by", "Vehicles", ["car", "engine", "doppler"], 4.0, "Engine hum passing with a Doppler shift."),
        new("swish_short", "Quick Swish", "Transitions", ["swipe", "fast", "cut"], 0.4, "Very short swipe for fast cuts and text."),
        new("tape_stop", "Tape Stop", "Transitions", ["slow down", "stop", "rewind"], 1.0, "Tone slowing to a halt like a stopped tape."),
        new("punch", "Punch", "Impacts", ["hit", "fight", "smack"], 0.4, "Tight punchy body hit."),
        new("camera_shutter", "Camera Shutter", "Foley", ["photo", "snap", "click"], 0.35, "Two-part mechanical shutter click."),
        new("typewriter", "Typewriter", "Foley", ["typing", "keys", "text"], 2.0, "Typewriter keys with a bell at the end."),
        new("door_knock", "Door Knock", "Foley", ["knock", "door", "wood"], 1.2, "Three knocks on a wooden door."),
        new("clock_tick", "Clock Ticking", "Foley", ["time", "tick", "countdown"], 4.0, "Steady tick-tock."),
        new("success", "Success", "Interface", ["win", "correct", "done"], 1.0, "Bright rising three-note chime."),
        new("error_buzz", "Error Buzz", "Interface", ["wrong", "fail", "buzzer"], 0.6, "Low buzzer for mistakes."),
        new("cash", "Cash Register", "Interface", ["money", "sale", "ding"], 1.2, "Drawer rattle and a bright ding."),
        new("level_up", "Level Up", "Game", ["game", "power up", "arpeggio"], 1.0, "Fast rising game arpeggio."),
        new("coin", "Coin", "Game", ["collect", "game", "pickup"], 0.5, "Two-note coin pickup."),
        new("magic", "Magic Sparkle", "Fantasy", ["shimmer", "sparkle", "spell"], 2.0, "Glittering high shimmer."),
        new("birds", "Birds", "Ambience", ["nature", "morning", "chirp"], 6.0, "Light bird chirps over soft air."),
        new("applause", "Applause", "Crowd", ["clap", "audience", "cheer"], 5.0, "Room of clapping hands rising and fading."),
    ];

    public static SfxDef? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    /// <summary>Overridable for tests.</summary>
    public static string CacheFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdenvoFrame", "sfx");

    /// <summary>Returns the cached WAV for an effect, generating it on first use.</summary>
    public static string EnsureFile(SfxDef def)
    {
        Directory.CreateDirectory(CacheFolder);
        var path = Path.Combine(CacheFolder, $"{def.Id}.wav");
        if (File.Exists(path)) return path;
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Wav(Render(def)));
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>Interleaved stereo float samples in -1..1.</summary>
    public static float[] Render(SfxDef def)
    {
        var n = (int)(def.Seconds * Rate);
        var l = new double[n];
        var r = new double[n];
        // Stable seed (string.GetHashCode is randomised per process): the same id always renders the same sound.
        var rng = new Random(def.Id.Aggregate(17, (h, c) => unchecked(h * 31 + c)) & 0x7FFFFFFF);
        double Noise() => rng.NextDouble() * 2 - 1;
        double T(int i) => i / (double)Rate;
        var dur = def.Seconds;

        void Mono(Func<int, double> f, double pan = 0)
        {
            var gl = Math.Sqrt(0.5 * (1 - pan));
            var gr = Math.Sqrt(0.5 * (1 + pan));
            for (var i = 0; i < n; i++) { var v = f(i); l[i] += v * gl * 1.414; r[i] += v * gr * 1.414; }
        }

        switch (def.Id)
        {
            case "whoosh":
            case "whoosh_long":
            {
                var lp = new OnePole();
                for (var i = 0; i < n; i++)
                {
                    var x = T(i) / dur;
                    var env = Math.Sin(Math.PI * Math.Pow(x, 0.8));
                    lp.Cutoff(300 + 5500 * env);
                    var v = lp.Run(Noise()) * env * env * 1.6;
                    var pan = -1 + 2 * x;
                    l[i] += v * Math.Sqrt(0.5 * (1 - pan)) * 1.4;
                    r[i] += v * Math.Sqrt(0.5 * (1 + pan)) * 1.4;
                }
                break;
            }
            case "swoosh_reverse":
            {
                var lp = new OnePole();
                Mono(i =>
                {
                    var x = T(i) / dur;
                    var env = Math.Pow(x, 2.5);
                    lp.Cutoff(200 + 7000 * env);
                    return lp.Run(Noise()) * env * 1.8;
                });
                break;
            }
            case "impact":
                Mono(i =>
                {
                    var t = T(i);
                    var thump = Math.Sin(2 * Math.PI * (55 * t + 60 * (1 - Math.Exp(-t * 25)) / 25)) * Math.Exp(-t * 6);
                    var crack = Noise() * Math.Exp(-t * 45);
                    return 0.9 * thump + 0.45 * crack;
                });
                break;
            case "cinematic_hit":
            {
                var lp = new OnePole();
                lp.Cutoff(180);
                Mono(i =>
                {
                    var t = T(i);
                    var boom = Math.Sin(2 * Math.PI * (42 * t + 50 * (1 - Math.Exp(-t * 12)) / 12)) * Math.Exp(-t * 1.6);
                    var rumble = lp.Run(Noise()) * Math.Exp(-t * 1.1) * 2.2;
                    var crack = Noise() * Math.Exp(-t * 30) * 0.5;
                    return 0.85 * boom + 0.5 * rumble + crack;
                });
                break;
            }
            case "boom":
            {
                double phase = 0;
                Mono(i =>
                {
                    var t = T(i);
                    phase += (30 + 70 * Math.Exp(-t * 3)) / Rate;
                    return Math.Sin(2 * Math.PI * phase) * Math.Exp(-t * 1.8) * 0.95;
                });
                break;
            }
            case "riser":
            {
                var hp = new OnePole();
                double phase = 0;
                Mono(i =>
                {
                    var x = T(i) / dur;
                    var f = 80 + 900 * x * x;
                    phase += f / Rate;
                    var saw = 2 * (phase - Math.Floor(phase)) - 1;
                    hp.Cutoff(400 + 8000 * x);
                    var air = hp.Run(Noise());
                    var env = Math.Pow(x, 1.6);
                    return (0.35 * saw + 0.6 * air) * env;
                });
                break;
            }
            case "drop":
            {
                double phase = 0;
                Mono(i =>
                {
                    var x = T(i) / dur;
                    var f = 900 * Math.Pow(0.05, x);
                    phase += f / Rate;
                    return Math.Sin(2 * Math.PI * phase) * (1 - x) * 0.8;
                });
                break;
            }
            case "swish_short":
            {
                var lp = new OnePole();
                Mono(i => { var x = T(i) / dur; var env = Math.Sin(Math.PI * x); lp.Cutoff(1500 + 7000 * env); return lp.Run(Noise()) * env * env * 1.8; });
                break;
            }
            case "tape_stop":
            {
                double phase = 0;
                Mono(i =>
                {
                    var x = T(i) / dur;
                    phase += 220 * Math.Pow(1 - x, 2) / Rate;
                    var v = Math.Sin(2 * Math.PI * phase) + 0.5 * Math.Sin(4 * Math.PI * phase) + 0.25 * Math.Sin(6 * Math.PI * phase);
                    return v * 0.5 * (1 - Math.Pow(x, 4));
                });
                break;
            }
            case "punch":
            {
                var lp = new OnePole();
                lp.Cutoff(1200);
                Mono(i => { var t = T(i); return Math.Sin(2 * Math.PI * (90 * t + 40 * (1 - Math.Exp(-t * 60)) / 60)) * Math.Exp(-t * 14) * 0.9 + lp.Run(Noise()) * Math.Exp(-t * 60) * 1.2; });
                break;
            }
            case "camera_shutter":
                Mono(i => { var t = T(i); double Click(double s) => t < s ? 0 : Noise() * Math.Exp(-(t - s) * 220) + Math.Sin(2 * Math.PI * 3100 * (t - s)) * Math.Exp(-(t - s) * 120) * 0.5; return 0.7 * Click(0) + 0.55 * Click(0.11); });
                break;
            case "typewriter":
                Mono(i =>
                {
                    var t = T(i);
                    var v = 0.0;
                    for (var k = 0; k < 11; k++) { var s = k * 0.15 + (k % 3) * 0.02; if (t >= s) v += (Noise() * 0.8 + Math.Sin(2 * Math.PI * 1800 * (t - s)) * 0.4) * Math.Exp(-(t - s) * 90); }
                    var bell = t > 1.75 ? Math.Sin(2 * Math.PI * 2093 * (t - 1.75)) * Math.Exp(-(t - 1.75) * 6) * 0.6 : 0;
                    return v * 0.6 + bell;
                });
                break;
            case "door_knock":
            {
                var lp = new OnePole();
                lp.Cutoff(900);
                Mono(i => { var t = T(i); var v = 0.0; foreach (var s in new[] { 0.05, 0.33, 0.6 }) if (t >= s) v += (Math.Sin(2 * Math.PI * 180 * (t - s)) * 0.8 + lp.Run(Noise()) * 0.6) * Math.Exp(-(t - s) * 35); return v; });
                break;
            }
            case "clock_tick":
                Mono(i => { var t = T(i); var beat = t % 1.0; var high = (int)Math.Floor(t) % 2 == 0; return Math.Sin(2 * Math.PI * (high ? 3200 : 2500) * beat) * Math.Exp(-beat * 260) * 0.8 + Noise() * Math.Exp(-beat * 400) * 0.3; }, 0);
                break;
            case "success":
                Mono(i => { var t = T(i); double Tone(double f, double s) => t < s ? 0 : (Math.Sin(2 * Math.PI * f * (t - s)) + 0.25 * Math.Sin(4 * Math.PI * f * (t - s))) * Math.Exp(-(t - s) * 5); return 0.35 * (Tone(659.3, 0) + Tone(830.6, 0.09) + Tone(987.8, 0.18)); });
                break;
            case "error_buzz":
                Mono(i => { var t = T(i); var sq = Math.Sign(Math.Sin(2 * Math.PI * 110 * t)) * 0.5 + Math.Sign(Math.Sin(2 * Math.PI * 116 * t)) * 0.5; var gate = t < 0.22 || (t > 0.3 && t < 0.52) ? 1 : 0; return sq * gate * 0.45; });
                break;
            case "cash":
                Mono(i => { var t = T(i); var rattle = t < 0.35 ? Noise() * (1 + Math.Sin(2 * Math.PI * 30 * t)) * 0.25 * (1 - t / 0.35) : 0; var ding = t > 0.3 ? (Math.Sin(2 * Math.PI * 2637 * (t - 0.3)) + 0.4 * Math.Sin(2 * Math.PI * 3951 * (t - 0.3))) * Math.Exp(-(t - 0.3) * 4) * 0.5 : 0; return rattle + ding; });
                break;
            case "level_up":
            {
                double phase = 0;
                Mono(i => { var t = T(i); var step = Math.Min(7, (int)(t / 0.09)); var f = 523.25 * Math.Pow(2, new[] { 0, 4, 7, 12, 16, 19, 24, 28 }[step] / 12.0); phase += f / Rate; return (2 * (phase - Math.Floor(phase)) - 1) * 0.35 * Math.Exp(-(t % 0.09) * 8) * (t < 0.85 ? 1 : Math.Max(0, 1 - (t - 0.85) / 0.15)); });
                break;
            }
            case "coin":
                Mono(i => { var t = T(i); var f = t < 0.08 ? 987.8 : 1318.5; return Math.Sign(Math.Sin(2 * Math.PI * f * t)) * 0.3 * Math.Exp(-Math.Max(0, t - 0.08) * 7); });
                break;
            case "magic":
                Mono(i =>
                {
                    var t = T(i);
                    var v = 0.0;
                    for (var k = 0; k < 6; k++) { var f = 2000 + 600 * k + 300 * Math.Sin(t * (3 + k)); v += Math.Sin(2 * Math.PI * f * t + k) * (0.5 + 0.5 * Math.Sin(t * (11 + 3 * k))); }
                    return v / 6 * 0.7 * Math.Sin(Math.PI * t / dur) + Noise() * 0.05 * Math.Sin(Math.PI * t / dur);
                }, 0.2);
                break;
            case "birds":
            {
                var hp = new OnePole();
                Mono(i =>
                {
                    var t = T(i);
                    var air = hp.Run(Noise()) * 0.05;
                    var chirp = 0.0;
                    foreach (var s in new[] { 0.3, 0.45, 1.6, 1.72, 1.84, 3.1, 4.2, 4.33, 5.3 })
                        if (t >= s && t < s + 0.09) { var u = (t - s) / 0.09; chirp += Math.Sin(2 * Math.PI * (3200 + 1800 * u) * (t - s)) * Math.Sin(Math.PI * u); }
                    return air + chirp * 0.5;
                }, -0.2);
                break;
            }
            case "applause":
            {
                var lp = new OnePole();
                lp.Cutoff(4500);
                Mono(i =>
                {
                    var t = T(i);
                    var env = Math.Min(1, t / 0.6) * Math.Min(1, (dur - t) / 1.5);
                    // Many random claps: noise bursts gated by a fast random envelope.
                    var clap = rng.NextDouble() < 0.02 ? 1.0 : 0.0;
                    return lp.Run(Noise() * (0.35 + clap * 2)) * env * 0.9;
                });
                break;
            }
            case "ui_click":
                Mono(i => { var t = T(i); return (Math.Sin(2 * Math.PI * 2400 * t) * 0.7 + Noise() * 0.3) * Math.Exp(-t * 180); });
                break;
            case "notification":
                Mono(i =>
                {
                    var t = T(i);
                    double Bell(double f, double start) => t < start ? 0 : (Math.Sin(2 * Math.PI * f * (t - start)) + 0.3 * Math.Sin(2 * Math.PI * f * 2.76 * (t - start))) * Math.Exp(-(t - start) * 5);
                    return 0.45 * Bell(1046.5, 0) + 0.45 * Bell(1568, 0.16);
                });
                break;
            case "pop":
            {
                double phase = 0;
                Mono(i => { var t = T(i); phase += (300 + 900 * Math.Exp(-t * 40)) / Rate; return Math.Sin(2 * Math.PI * phase) * Math.Exp(-t * 28) * 0.8; });
                break;
            }
            case "glitch":
            {
                var hold = 0.0;
                var holdLeft = 0;
                Mono(i =>
                {
                    var t = T(i);
                    var segment = (int)(t * 22);
                    var on = (segment * 2654435761u >> 7) % 3 != 0;
                    if (holdLeft-- <= 0) { hold = Noise() * 0.9; holdLeft = 40 + (segment % 5) * 60; }
                    var tone = Math.Sign(Math.Sin(2 * Math.PI * (200 + segment % 7 * 140) * t)) * 0.35;
                    return on ? (segment % 2 == 0 ? hold : tone) : 0;
                });
                break;
            }
            case "scifi_laser":
            {
                double phase = 0;
                Mono(i => { var t = T(i); phase += (2600 * Math.Exp(-t * 9) + 120) / Rate; return Math.Sign(Math.Sin(2 * Math.PI * phase)) * 0.35 * Math.Exp(-t * 6); });
                break;
            }
            case "scifi_drone":
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var env = Math.Min(1, t / 1.5) * Math.Min(1, (dur - t) / 1.5);
                    l[i] += (Math.Sin(2 * Math.PI * 70 * t) + 0.6 * Math.Sin(2 * Math.PI * 140.7 * t) + 0.3 * Math.Sin(2 * Math.PI * 211 * t)) * 0.28 * env;
                    r[i] += (Math.Sin(2 * Math.PI * 70.6 * t) + 0.6 * Math.Sin(2 * Math.PI * 141.3 * t) + 0.3 * Math.Sin(2 * Math.PI * 210.2 * t)) * 0.28 * env;
                }
                break;
            case "cartoon_boing":
            {
                double phase = 0;
                Mono(i => { var t = T(i); phase += (220 + 140 * Math.Exp(-t * 3) * Math.Sin(2 * Math.PI * 14 * t)) / Rate; return Math.Sin(2 * Math.PI * phase) * Math.Exp(-t * 3.5) * 0.8; });
                break;
            }
            case "cartoon_slide":
            {
                double phase = 0;
                Mono(i => { var x = T(i) / dur; phase += (500 + 900 * Math.Sin(Math.PI * x)) / Rate; return Math.Sin(2 * Math.PI * phase) * Math.Sin(Math.PI * x) * 0.6; });
                break;
            }
            case "footsteps":
            {
                var lp = new OnePole();
                lp.Cutoff(900);
                Mono(i =>
                {
                    var t = T(i) % 0.6;
                    return (lp.Run(Noise()) * 2.5 + Math.Sin(2 * Math.PI * 90 * t) * 0.6) * Math.Exp(-t * 28) * 0.9;
                });
                break;
            }
            case "mechanical_clank":
                Mono(i =>
                {
                    var t = T(i);
                    double[] modes = [523, 1187, 1903, 2771, 3540];
                    var s = 0.0;
                    for (var k = 0; k < modes.Length; k++) s += Math.Sin(2 * Math.PI * modes[k] * t) * Math.Exp(-t * (4 + k * 2.5)) / (k + 1);
                    return s * 0.55 + Noise() * Math.Exp(-t * 60) * 0.4;
                });
                break;
            case "wind":
            {
                var lp1 = new OnePole();
                var lp2 = new OnePole();
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var gust = 0.55 + 0.45 * Math.Sin(2 * Math.PI * 0.21 * t) * Math.Sin(2 * Math.PI * 0.07 * t + 1);
                    lp1.Cutoff(250 + 650 * gust);
                    lp2.Cutoff(230 + 600 * gust);
                    var fade = Math.Min(1, t / 0.8) * Math.Min(1, (dur - t) / 0.8);
                    l[i] += lp1.Run(Noise()) * gust * 2.6 * fade;
                    r[i] += lp2.Run(Noise()) * gust * 2.6 * fade;
                }
                break;
            }
            case "rain":
            {
                var hp = new OnePole();
                hp.Cutoff(3500);
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var fade = Math.Min(1, t / 0.6) * Math.Min(1, (dur - t) / 0.6);
                    var bed = (Noise() - hp.Run(Noise())) * 0.18;
                    var drop = rng.NextDouble() < 0.0016 ? (rng.NextDouble() - 0.5) * 1.4 : 0;
                    var side = rng.NextDouble() < 0.5;
                    l[i] += (bed + (side ? drop : 0)) * fade;
                    r[i] += (bed * 0.95 + (side ? 0 : drop)) * fade;
                }
                break;
            }
            case "thunder":
            {
                var lp = new OnePole();
                lp.Cutoff(140);
                Mono(i =>
                {
                    var t = T(i);
                    var crack = t < 0.35 ? Noise() * Math.Exp(-t * 9) * 0.6 : 0;
                    var rumble = lp.Run(Noise()) * 4.5 * Math.Exp(-t * 0.8) * (0.7 + 0.3 * Math.Sin(2 * Math.PI * 1.3 * t));
                    return crack + rumble;
                });
                break;
            }
            case "ocean":
            {
                var lp1 = new OnePole();
                var lp2 = new OnePole();
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var swell = Math.Pow(0.5 + 0.5 * Math.Sin(2 * Math.PI * t / 5 - Math.PI / 2), 2);
                    lp1.Cutoff(300 + 2500 * swell);
                    lp2.Cutoff(320 + 2400 * swell);
                    l[i] += lp1.Run(Noise()) * (0.25 + swell) * 1.3;
                    r[i] += lp2.Run(Noise()) * (0.25 + swell) * 1.3;
                }
                break;
            }
            case "fire":
            {
                var lp = new OnePole();
                lp.Cutoff(500);
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var fade = Math.Min(1, t / 0.5) * Math.Min(1, (dur - t) / 0.5);
                    var bed = lp.Run(Noise()) * 0.9;
                    var crackle = rng.NextDouble() < 0.0009 ? Noise() * 1.1 : 0;
                    l[i] += (bed + crackle) * fade;
                    r[i] += (bed + (rng.NextDouble() < 0.0009 ? Noise() * 1.1 : 0)) * fade;
                }
                break;
            }
            case "water_drip":
            {
                double phase = 0;
                Mono(i =>
                {
                    var t = T(i) % 0.5;
                    if (t < 1.0 / Rate) phase = 0;
                    phase += (700 + 900 * (1 - Math.Exp(-t * 60))) / Rate;
                    return Math.Sin(2 * Math.PI * phase) * Math.Exp(-t * 22) * 0.7;
                });
                break;
            }
            case "horror_drone":
                for (var i = 0; i < n; i++)
                {
                    var t = T(i);
                    var env = Math.Min(1, t / 2) * Math.Min(1, (dur - t) / 2);
                    var a = Math.Sin(2 * Math.PI * 55 * t) + Math.Sin(2 * Math.PI * 58.3 * t) + 0.5 * Math.Sin(2 * Math.PI * 77.8 * t);
                    l[i] += a * 0.22 * env * (0.8 + 0.2 * Math.Sin(2 * Math.PI * 0.3 * t));
                    r[i] += (Math.Sin(2 * Math.PI * 55.4 * t) + Math.Sin(2 * Math.PI * 58 * t) + 0.5 * Math.Sin(2 * Math.PI * 78.6 * t)) * 0.22 * env;
                }
                break;
            case "heartbeat":
                Mono(i =>
                {
                    var t = T(i) % 1.5;
                    double Beat(double s) => t < s ? 0 : Math.Sin(2 * Math.PI * 50 * (t - s)) * Math.Exp(-(t - s) * 18);
                    return 0.9 * Beat(0) + 0.7 * Beat(0.28);
                });
                break;
            case "vehicle_pass":
            {
                double phase = 0;
                for (var i = 0; i < n; i++)
                {
                    var x = T(i) / dur;
                    var closeness = Math.Exp(-Math.Pow((x - 0.5) * 5, 2));
                    var doppler = 1 + 0.12 * Math.Tanh((0.5 - x) * 6);
                    phase += 62 * doppler / Rate;
                    var engine = (2 * (phase - Math.Floor(phase)) - 1) * 0.5 + Math.Sin(2 * Math.PI * phase * 2) * 0.3 + Noise() * 0.15;
                    var v = engine * (0.08 + closeness) * 0.8;
                    var pan = Math.Tanh((x - 0.5) * 6);
                    l[i] += v * Math.Sqrt(0.5 * (1 - pan)) * 1.4;
                    r[i] += v * Math.Sqrt(0.5 * (1 + pan)) * 1.4;
                }
                break;
            }
            default:
                throw new ArgumentException($"Unknown sound effect '{def.Id}'.");
        }

        // Normalise to -1 dBFS peak with tiny fades so no effect clicks at its edges.
        var peak = 1e-9;
        for (var i = 0; i < n; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
        var gain = 0.891 / peak;
        var fadeN = Math.Min(n / 4, Rate / 400);
        var output = new float[n * 2];
        for (var i = 0; i < n; i++)
        {
            var edge = Math.Min(1, Math.Min(i, n - 1 - i) / (double)Math.Max(1, fadeN));
            output[i * 2] = (float)(l[i] * gain * edge);
            output[i * 2 + 1] = (float)(r[i] * gain * edge);
        }
        return output;
    }

    /// <summary>16-bit PCM stereo WAV.</summary>
    public static byte[] Wav(float[] stereo)
    {
        var dataBytes = stereo.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(Rate);
        w.Write(Rate * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (var s in stereo) w.Write((short)Math.Round(Math.Clamp(s, -1f, 1f) * 32767));
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>Peak per bucket (0..1) for small waveform drawings.</summary>
    public static float[] Peaks(float[] stereo, int buckets)
    {
        var frames = stereo.Length / 2;
        var peaks = new float[buckets];
        for (var i = 0; i < frames; i++)
        {
            var b = (int)((long)i * buckets / Math.Max(1, frames));
            var v = Math.Max(Math.Abs(stereo[i * 2]), Math.Abs(stereo[i * 2 + 1]));
            if (v > peaks[b]) peaks[b] = v;
        }
        return peaks;
    }

    /// <summary>One-pole low-pass filter with a settable cutoff.</summary>
    private sealed class OnePole
    {
        private double _a = 0.1, _y;
        public void Cutoff(double hz) => _a = 1 - Math.Exp(-2 * Math.PI * Math.Clamp(hz, 10, 20000) / Rate);
        public double Run(double x) => _y += _a * (x - _y);
    }
}
