using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using RootView.Bridge;
using RootView.Physics;
using RootView.Rendering;
using UnityEditor;
using UnityEngine;

namespace RootView.EditorTools
{
    /// <summary>A particle as the installed ROOT's TDatabasePDG describes it.</summary>
    public sealed class ParticleInfo
    {
        public int Pdg;
        public string Name;
        public double Charge, Mass;
        public string Class;
    }

    /// <summary>
    /// What the editor needs to make and play events: the particle table and the line styles, both
    /// asked of the installed ROOT through the bridge; the particle gun; and the clock that moves
    /// animation time in edit mode.
    /// </summary>
    [InitializeOnLoad]
    public static class EventTools
    {
        private static List<ParticleInfo> particles;
        private static readonly ParticleGun gun = new ParticleGun();

        static EventTools()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // an asset import worker: nothing of RootView runs there (see ToolchainSettings.Save)
            EventQueue.Attach(gun);
            EventPlayer.Listen();
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= SaveSession;
            AssemblyReloadEvents.beforeAssemblyReload += SaveSession;
            EditorApplication.quitting -= SaveSession;
            EditorApplication.quitting += SaveSession;
            RestoreSession();
        }

        public static ParticleGun Gun => gun;

        // ---- what ROOT knows -----------------------------------------------------------------

        /// <summary>The particle table, from the bridge; empty if the bridge is not built.</summary>
        public static IReadOnlyList<ParticleInfo> Particles
        {
            get
            {
                if (particles != null) return particles;
                particles = new List<ParticleInfo>();
                if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Supports("pdg")) return particles;
                BridgeResult result = Toolchain.RunBridge("pdg");
                if (result.Ok && result.Json["particles"] is JArray rows)
                    foreach (JToken row in rows)
                        particles.Add(new ParticleInfo
                        {
                            Pdg = row.Value<int>("pdg"), Name = row.Value<string>("name"), Charge = row.Value<double>("charge"),
                            Mass = row.Value<double>("mass"), Class = row.Value<string>("class"),
                        });
                return particles;
            }
        }

        public static ParticleInfo Particle(int pdg)
        {
            foreach (ParticleInfo info in Particles)
                if (info.Pdg == pdg) return info;
            // Nuclei are not in ROOT's table; their code says what they are (NuclearCode).
            if (!NuclearCode.IsNucleus(pdg)) return null;
            if (!nuclei.TryGetValue(pdg, out ParticleInfo nucleus))
            {
                string name = NuclearCode.Name(pdg);
                nucleus = name == null ? null : new ParticleInfo { Pdg = pdg, Name = name, Charge = NuclearCode.Charge(pdg), Mass = NuclearCode.MassGeV(pdg), Class = "Nucleus" };
                nuclei[pdg] = nucleus;
            }
            return nucleus;
        }

        private static readonly Dictionary<int, ParticleInfo> nuclei = new Dictionary<int, ParticleInfo>();

        /// <summary>Loads ROOT's line-style dash patterns into the shaders, once. Says where they came from.</summary>
        public static string EnsureLineStyles()
        {
            if (RootLineStyles.Known) return RootLineStyles.Source;
            // Asked of ROOT once per session of the editor, not after every script reload.
            string kept = SessionState.GetString(LineStylesKey, string.Empty);
            if (kept.Length > 0)
            {
                string[] lines = kept.Split('\n');
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon > 0 && int.TryParse(lines[i].Substring(0, colon), out int style)) RootLineStyles.Set(style, lines[i].Substring(colon + 1));
                }
                RootLineStyles.Publish(lines[0]);
                return RootLineStyles.Source;
            }
            if (!Toolchain.BridgeIsBuilt || !Toolchain.BridgeCapabilities.Supports("style"))
            {
                RootLineStyles.Publish(null);
                return RootLineStyles.Source;
            }
            BridgeResult result = Toolchain.RunBridge("style");
            if (result.Ok && result.Json["lineStyles"] is JArray styles)
            {
                string source = "ROOT " + result.Json.Value<string>("rootVersion");
                var keep = new System.Text.StringBuilder(source);
                foreach (JToken style in styles)
                {
                    RootLineStyles.Set(style.Value<int>("style"), style.Value<string>("dash"));
                    keep.Append('\n').Append(style.Value<int>("style")).Append(':').Append(style.Value<string>("dash"));
                }
                RootLineStyles.Publish(source);
                SessionState.SetString(LineStylesKey, keep.ToString());
            }
            else RootLineStyles.Publish(null);
            return RootLineStyles.Source;
        }

        private const string LineStylesKey = "RootView.LineStyles";

        // ---- firing --------------------------------------------------------------------------

        /// <summary>The detector a fired event is drawn on, with its track layer; null if none is shown.</summary>
        public static TrackLayer LayerOnDetector()
        {
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null) continue;
                TrackLayer layer = renderer.GetComponent<TrackLayer>();
                if (layer == null)
                {
                    layer = renderer.gameObject.AddComponent<TrackLayer>();
                    layer.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
                    if (restored != null && restored.HasLayer)
                    {
                        layer.WholeTracks = false; // the player draws the event; its end is a press of End away (EventPlayer.End)
                        layer.HiddenOpacity = restored.HiddenOpacity;
                    }
                }
                return layer;
            }
            return null;
        }

        /// <summary>The layer that draws hits, on the detector that is shown; null if none is.</summary>
        public static HitLayer HitsOnDetector()
        {
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null) continue;
                HitLayer layer = renderer.GetComponent<HitLayer>();
                if (layer == null)
                {
                    layer = renderer.gameObject.AddComponent<HitLayer>();
                    layer.hideFlags = renderer.gameObject.hideFlags & HideFlags.DontSave;
                    if (restored != null && restored.HasHitLayer)
                    {
                        layer.Size = restored.HitSize;
                        layer.ColourBy = (HitColour)restored.HitColourBy;
                        layer.AllHits = false; // as tracks: the player shows the hits; the whole event is its end (EventPlayer.End)
                    }
                }
                return layer;
            }
            return null;
        }

        /// <summary>How far particles are followed: to the edge of the detector that is shown, with some room.</summary>
        public static StepperOptions OptionsForShownDetector()
        {
            StepperOptions options = StepperOptions.Default;
            foreach (DetectorRenderer renderer in DetectorRenderer.All)
            {
                if (renderer == null || renderer.LastReport == null || renderer.LastReport.SolidsDrawn == 0) continue;
                Vec3 min = renderer.LastReport.DetectorMin, max = renderer.LastReport.DetectorMax;
                Vec3 room = (max - min) * 0.02;
                return options.Within(min - room, max + room);
            }
            options.MaxPathCm = 2000;
            return options;
        }

        /// <summary>Fires shots through a field and shows them. The clock is left at the event's start, running if asked.</summary>
        public static Physics.Event Fire(IReadOnlyList<Shot> shots, IField field, bool play = true)
        {
            EnsureLineStyles();
            LayerOnDetector();
            HitsOnDetector();
            Physics.Event made = gun.Fire(shots, field, OptionsForShownDetector());
            // Played, or left at its beginning — where nothing has happened yet and the player reveals it.
            if (play) Play();
            SceneView.RepaintAll();
            return made;
        }

        /// <summary>A shot of a particle known to ROOT's table, by PDG code. Angles in degrees.</summary>
        public static Shot ShotOf(int pdg, double momentum, double thetaDegrees, double phiDegrees, Vec3 vertex = default)
        {
            ParticleInfo info = Particle(pdg);
            if (info == null) throw new ArgumentException($"ROOT's particle table has no PDG code {pdg}.");
            return new Shot
            {
                Pdg = pdg, Charge = info.Charge, Mass = info.Mass, Vertex = vertex,
                Momentum = Shot.Direction(momentum, thetaDegrees * Math.PI / 180, phiDegrees * Math.PI / 180),
            };
        }

        // ---- the clock, in edit mode -----------------------------------------------------------

        // The player moves the clock; here it is only told how much time has passed. In play mode
        // the game's own update tells it (PlayDirector), so that a built player needs no editor.
        public static bool Playing => EventPlayer.Playing;
        public static bool Loop { get => EventPlayer.Loop; set => EventPlayer.Loop = value; }
        /// <summary>Seconds a whole event takes to play at speed 1.</summary>
        public static float Duration { get => (float)EventPlayer.Duration; set => EventPlayer.Duration = value; }
        public static float Speed { get => (float)EventPlayer.Speed; set => EventPlayer.Speed = value; }

        private static double lastTick, lastLook;

        public static void Play()
        {
            EventPlayer.Play();
            lastTick = EditorApplication.timeSinceStartup;
        }

        public static void Pause() => EventPlayer.Pause();

        // Moves animation time while playing, and asks the Scene view to redraw — only then. Nothing
        // is forced: this is the editor's own update, and it idles when the clock does.
        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup, elapsed = now - lastTick;
            lastTick = now;
            // An event with no layer to draw it (the detector was opened after the event was made,
            // or the editor was restarted): looked for now and then, not every tick.
            if (now - lastLook > 0.5)
            {
                lastLook = now;
                if (!EventQueue.Current.IsEmpty)
                {
                    LayerOnDetector();
                    if (EventQueue.Current.Hits.Count > 0) HitsOnDetector();
                }
            }
            if (EditorApplication.isPlaying || !EventPlayer.Playing) return;
            // A stall (a compile, a dialog) is not time the event should jump over.
            if (EventPlayer.Advance(Math.Min(elapsed, 0.25))) SceneView.RepaintAll();
        }

        // ---- what is being looked at, kept --------------------------------------------------------

        // The events, how they are drawn and what is filtered, written out before the scripts are
        // reloaded (which is also how play mode begins and ends) and when the editor closes, and
        // taken up again afterwards. In the Library: it is this machine's working state, rebuilt
        // by firing again, and not something to commit.
        [Serializable]
        private sealed class Session
        {
            public ParticleStyleTable Style;
            public EventFilter Filter;
            public int Index = -1;
            public double Clock;
            public bool Playing, Loop = true, Continuous, KeepTime = true, SkipQuiet = true;
            public double Duration = 4, Speed = 1, Pace = 1, SecondsPerMicrosecond;
            public bool WholeTracks, OutsideDetector, HideTracks, HideHits, HidePassive;
            public float HiddenOpacity = 0.35f;
            public bool HasLayer;
            public List<ScoringSurface> Surfaces = new List<ScoringSurface>();
            public BeamSetup Beams = new BeamSetup();
            public bool HasHitLayer, AllHits;
            public float HitSize = 7f;
            public int HitColourBy;
        }

        private static string SessionDirectory => System.IO.Path.Combine(Toolchain.ProjectDirectory, "Library", "RootView");
        public static string SessionEventsPath => System.IO.Path.Combine(SessionDirectory, "session-events.rve");
        private static string SessionPath => System.IO.Path.Combine(SessionDirectory, "session.json");
        private static long savedVersion = -1;
        private static Session restored;

        public static void SaveSession()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return; // see ToolchainSettings.Save
            // attract mode is a passing state: what it set is put back before the session is written
            if (AttractMode.On) AttractMode.Switch(false);
            try
            {
                System.IO.Directory.CreateDirectory(SessionDirectory);
                if (EventPlayer.Version != savedVersion)
                {
                    EventIO.Save(SessionEventsPath, EventPlayer.Events);
                    savedVersion = EventPlayer.Version;
                }
                var session = new Session
                {
                    Style = ParticleStyleTable.Current, Filter = EventFilter.Current, Index = EventPlayer.Index, Clock = EventQueue.Clock,
                    Playing = EventPlayer.Playing, Loop = EventPlayer.Loop, Continuous = EventPlayer.Continuous, KeepTime = EventPlayer.KeepTime, SkipQuiet = EventPlayer.SkipQuiet,
                    Duration = EventPlayer.Duration, Speed = EventPlayer.Speed, Pace = EventPlayer.Pace, SecondsPerMicrosecond = EventPlayer.SecondsPerMicrosecond,
                    Surfaces = gun.Surfaces, Beams = gun.Beams, OutsideDetector = EventDrawing.OutsideDetector, HideTracks = !EventDrawing.ShowTracks, HideHits = !EventDrawing.ShowHits, HidePassive = !EventDrawing.PassiveMaterial,
                };
                foreach (HitLayer hits in HitLayer.All)
                {
                    if (hits == null) continue;
                    session.HasHitLayer = true;
                    session.HitSize = hits.Size;
                    session.HitColourBy = (int)hits.ColourBy;
                    session.AllHits = hits.AllHits;
                    break;
                }
                foreach (TrackLayer layer in TrackLayer.All)
                {
                    if (layer == null) continue;
                    session.HasLayer = true;
                    session.WholeTracks = layer.WholeTracks;
                    session.HiddenOpacity = layer.HiddenOpacity;
                    break;
                }
                System.IO.File.WriteAllText(SessionPath, JsonUtility.ToJson(session));
            }
            catch (Exception failure)
            {
                Debug.LogWarning("RootView: the events being looked at could not be kept for next time. " + failure.Message);
            }
        }

        private static void RestoreSession()
        {
            try
            {
                if (!System.IO.File.Exists(SessionPath)) return;
                Session session = JsonUtility.FromJson<Session>(System.IO.File.ReadAllText(SessionPath));
                if (session == null) return;
                if (session.Style != null && session.Style.Rules != null && session.Style.Default != null) ParticleStyleTable.Current = session.Style;
                if (session.Filter != null) EventFilter.Current = session.Filter;
                EventPlayer.Loop = session.Loop;
                EventPlayer.SkipQuiet = session.SkipQuiet;
                EventPlayer.Continuous = session.Continuous;
                EventPlayer.KeepTime = session.KeepTime;
                EventPlayer.Duration = session.Duration > 0 ? session.Duration : 4;
                EventPlayer.SecondsPerMicrosecond = Math.Max(0, session.SecondsPerMicrosecond);
                EventPlayer.Speed = 1; // the slow-down is the one control; a speed is no longer offered
                EventDrawing.OutsideDetector = session.OutsideDetector;
                EventDrawing.ShowTracks = !session.HideTracks;
                EventDrawing.ShowHits = !session.HideHits;
                EventDrawing.PassiveMaterial = !session.HidePassive;
                EventPlayer.Pace = 0; // the pacing by activity is no longer offered: time it is
                EventPlayer.SecondsPerMicrosecond = session.SecondsPerMicrosecond > 0 ? session.SecondsPerMicrosecond : EventPlayer.DefaultSecondsPerMicrosecond;
                if (session.Surfaces != null) gun.Surfaces = session.Surfaces;
                if (session.Beams != null) gun.Beams = session.Beams;
                restored = session;
                if (EventPlayer.Events.Count == 0 && System.IO.File.Exists(SessionEventsPath))
                {
                    List<Physics.Event> kept = EventIO.Load(SessionEventsPath);
                    if (kept.Count > 0)
                    {
                        EnsureLineStyles();
                        EventPlayer.Restore(kept, session.Index);
                        if (session.Index >= 0)
                        {
                            EventPlayer.Seek(session.Clock);
                            if (session.Playing) Play();
                        }
                        else EventQueue.Clear(); // they were kept, but none was being shown
                    }
                }
                savedVersion = EventPlayer.Version;
            }
            catch (Exception failure)
            {
                Debug.LogWarning("RootView: the events kept from last time could not be read and were left out. " + failure.Message);
            }
        }
    }
}
