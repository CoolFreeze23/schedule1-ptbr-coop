using System;
using System.Collections.Generic;
using MelonLoader;

namespace S1CoopTalk
{
    /// <summary>
    /// The features that can be switched off. Each one starts, runs and resets on its own, so one that breaks after a
    /// game update is stopped and named in the log instead of taking the others with it.
    /// </summary>
    public static class Parts
    {
        private const int MaxFailures = 25;

        private sealed class Part
        {
            public string Name;
            public Action Tick, Reset;
            public int Failures;
        }

        private static readonly List<Part> Active = new List<Part>();
        private static MelonPreferences_Category _prefs;

        public static void Begin(MelonPreferences_Category prefs) => _prefs = prefs;

        /// <summary>For the pieces other features build on, which cannot be switched off.</summary>
        public static void AddShared(string name, Action install, Action tick = null, Action reset = null) => Start(name, install, tick, reset);

        public static void Add(string name, string title, string about, Action install, Action tick = null, Action reset = null)
        {
            if (_prefs.CreateEntry(name, true, title, about).Value)
                Start(name, install, tick, reset);
        }

        private static void Start(string name, Action install, Action tick, Action reset)
        {
            try
            {
                install?.Invoke();
                Active.Add(new Part { Name = name, Tick = tick, Reset = reset });
            }
            catch (Exception e)
            {
                Mod.Log.Error($"{name} could not start: {e}");
            }
        }

        public static bool Has(string name) => Active.Exists(p => p.Name == name);

        public static void Tick()
        {
            for (int i = 0; i < Active.Count; i++)
            {
                Part p = Active[i];
                if (p.Tick != null)
                    Guard(p, p.Tick);
            }
        }

        public static void Reset()
        {
            foreach (Part p in Active)
                if (p.Reset != null)
                    Guard(p, p.Reset);
        }

        private static void Guard(Part p, Action run)
        {
            if (p.Failures >= MaxFailures)
                return;
            try
            {
                run();
            }
            catch (Exception e)
            {
                p.Failures++;
                if (p.Failures <= 2)
                    Mod.Log.Error($"{p.Name}: {e}");
                if (p.Failures == MaxFailures)
                    Mod.Log.Error($"{p.Name} keeps failing and is off until the game restarts");
            }
        }

        /// <summary>Tells every listener, also when one of them fails.</summary>
        public static void Raise(Delegate listeners, params object[] args)
        {
            if (listeners == null)
                return;
            foreach (Delegate listener in listeners.GetInvocationList())
                try
                {
                    listener.DynamicInvoke(args);
                }
                catch (Exception e)
                {
                    Mod.Log.Error($"{listener.Method.DeclaringType?.Name} failed: {e.InnerException ?? e}");
                }
        }
    }
}
