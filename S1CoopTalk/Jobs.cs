using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Employees;
using Il2CppScheduleOne.PlayerScripts;
using MelonLoader;
using UnityEngine;
using Job = S1CoopTalk.JobScan.Job;
using Kind = S1CoopTalk.JobScan.Kind;
using Place = Il2CppScheduleOne.Property.Property;

namespace S1CoopTalk
{
    /// <summary>The notebook page with everything that needs a person in the players' places, and who said they will do it.</summary>
    public static class Jobs
    {
        private const string Page = "Jobs", Prefix = "j:", Marker = "job ", SpotMarker = "job spot", Letter = "▼";
        private const float OpenSeconds = 5f, ClosedSeconds = 15f, TickSeconds = 0.5f, SpotSeconds = 90f, NearEnough = 1f;
        private const float NoticeSeconds = 60f, QuietAfterLoad = 60f, QuietAfterWake = 20f;
        private const float OldClaimSeconds = 15f, ClaimSeconds = 600f, GoneSeconds = 45f, SettleSeconds = 20f;
        private const int LooksBeforeGone = 2;

        private sealed class Group
        {
            public string Name;
            public Place Place;
            public float Away = float.MaxValue;
            public readonly List<Job> Jobs = new List<Job>();
        }

        private static MelonPreferences_Entry<bool> _notices;

        // What I said I would do, with the number of looks in a row that did not find it any more.
        private static readonly Dictionary<string, int> Mine = new Dictionary<string, int>();
        private static readonly Dictionary<string, Vector3> Pointed = new Dictionary<string, Vector3>();

        // Everybody's, with the time they were taken. The host also notes since when a job is missing.
        private static readonly Dictionary<string, float> Taken = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> Missing = new Dictionary<string, float>();
        private static readonly HashSet<string> FromLastTime = new HashSet<string>();

        private static readonly HashSet<string> ToTell = new HashSet<string>();
        private static string _spot = "";
        private static float _nextTick, _nextNotice;
        private static bool _open, _complained;

        public static void Install()
        {
            _notices = MelonPreferences.GetCategory("S1CoopTalk").CreateEntry("JobNotices", true, "Notices for finished batches",
                "A quiet line when a mix, an oven or a chemistry station is ready. The job list stays when this is off.");
            Menus.AddTab(0, new Panel.Tab { Name = Page, Title = () => Text.Pick("Jobs", "Serviços"), Rows = Rows, Empty = Empty, Note = Note });
            Claims.Changed += OnClaim;
            Claims.KeepWhile(Prefix, StillWanted);
            JobScan.Passed += AfterLook;
        }

        public static void Reset()
        {
            Mine.Clear();
            Pointed.Clear();
            Taken.Clear();
            Missing.Clear();
            FromLastTime.Clear();
            ToTell.Clear();
            _spot = "";
            _open = false;
        }

        public static void Tick()
        {
            bool open = Panel.IsOpen && Panel.OpenTab == Page;
            JobScan.Keep(open || Taken.Count > 0 ? OpenSeconds : ClosedSeconds);
            if (open && !_open)
                JobScan.Hurry();
            _open = open;
            if (ToTell.Count == 0 || Time.unscaledTime < _nextTick)
                return;
            _nextTick = Time.unscaledTime + TickSeconds;
            if (Time.unscaledTime >= _nextNotice)
                Tell();
        }

        // ---- The page ----

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            try
            {
                foreach (Group g in Groups())
                {
                    bool here = IsIn(g.Place);
                    rows.Add(new Panel.Row
                    {
                        Heading = true, Key = "h:" + g.Name, Text = g.Name,
                        Right = here ? Text.Pick("you're here", "você tá aqui") : g.Away < float.MaxValue ? Mathf.RoundToInt(g.Away) + " m" : null,
                    });
                    foreach (Job job in g.Jobs)
                        rows.Add(RowFor(job));
                }
            }
            catch (Exception e)
            {
                // The page must not stop the rest of the mod.
                if (!_complained)
                    Mod.Log.Warning("Job page: " + e.Message);
                _complained = true;
            }
            return rows;
        }

        private static Panel.Row RowFor(Job job)
        {
            string owner = Claims.OwnerOf(job.Key);
            bool mine = owner == Net.LocalName, taken = owner.Length > 0;
            bool marked = _spot == job.Key && Team.IsMarked(SpotMarker);
            var row = new Panel.Row
            {
                Key = job.Key, Text = Say(job), Detail = DetailOf(job), Icon = job.Icon,
                Right = mine ? Text.Pick("you're on it", "você vai") : taken ? Text.Pick($"{Ui.Safe(owner)} is on it", $"{Ui.Safe(owner)} vai") : job.Units > 0 ? job.Units + "x" : null,
                Confirm = () => Take(job.Key, mine),
                ConfirmLabel = mine ? Text.Pick("leave it", "deixar") : taken ? Text.Pick("I'll take over", "deixa comigo") : Text.Pick("I'll do it", "eu vou"),
            };
            if (taken)
            {
                row.Dot = Team.ColorOf(owner);
                row.DotLetter = Team.LetterOf(owner);
            }
            // My own jobs are marked already.
            if (!mine)
            {
                row.Second = () => ToggleSpot(job);
                row.SecondLabel = marked ? Text.Pick("unmark", "tirar marca") : Text.Pick("mark", "marcar");
            }
            return row;
        }

        private static List<Group> Groups()
        {
            var groups = new Dictionary<string, Group>();
            foreach (Job job in JobScan.Jobs.Values)
            {
                if (!groups.TryGetValue(job.PlaceCode, out Group g))
                    groups[job.PlaceCode] = g = new Group { Place = job.Place, Name = job.PlaceCode.Length > 0 ? Text.Display(job.PlaceName) : Text.Pick("Dealers", "Vapores") };
                g.Jobs.Add(job);
                Nearest(job, out float away);
                g.Away = Mathf.Min(g.Away, away);
            }
            var sorted = new List<Group>(groups.Values);
            foreach (Group g in sorted)
                g.Jobs.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : string.CompareOrdinal(a.Key, b.Key));
            sorted.Sort((a, b) => a.Jobs[0].Kind != b.Jobs[0].Kind ? a.Jobs[0].Kind.CompareTo(b.Jobs[0].Kind) : a.Away.CompareTo(b.Away));
            return sorted;
        }

        private static string Empty() => JobScan.DoneAt < 0f ? "" : Text.Pick("Nothing to do right now", "Tudo em dia");

        private static string Note()
        {
            if (JobScan.DoneAt < 0f)
                return Text.Pick("Taking a look…", "Dando uma olhada…");
            int count = JobScan.Jobs.Count;
            return count == 0 ? "" : Count(count, "1 thing is waiting", $"{count} things are waiting", "1 serviço esperando", $"{count} serviços esperando");
        }

        private static string Count(int n, string one, string many, string um, string varios) => n == 1 ? Text.Pick(one, um) : Text.Pick(many, varios);

        private static string Say(Job job)
        {
            int n = job.Count;
            string who = job.Names.Count > 0 ? Ui.Safe(job.Names[0]) : "";
            switch (job.Kind)
            {
                case Kind.Pay:
                    return Count(n, $"{who} hasn't been paid", $"{n} employees haven't been paid", $"{who} tá sem salário", $"{n} funcionários sem salário");
                case Kind.Home:
                    return Count(n, $"{who} has no locker", $"{n} employees have no locker", $"{who} tá sem armário", $"{n} funcionários sem armário");
                case Kind.Work:
                    return Text.Pick($"{who} stopped working", $"{who} parou de trabalhar");
                case Kind.Dry:
                    return Count(n, "A plant needs water", $"{n} plants need water", "Falta regar uma planta", $"Falta regar {n} plantas");
                case Kind.DryBed:
                    return Count(n, "A mushroom bed needs water", $"{n} mushroom beds need water", "Falta molhar um canteiro", $"Falta molhar {n} canteiros");
                case Kind.Name:
                    return Count(n, "New mix without a name", $"{n} new mixes without a name", "Mistura nova sem nome", $"{n} misturas novas sem nome");
                case Kind.Mix:
                    return Count(n, "Mix ready", $"{n} mixes ready", "Mistura pronta", $"{n} misturas prontas");
                case Kind.Oven:
                    return Count(n, "Oven ready", $"{n} ovens ready", "Forno pronto", $"{n} fornos prontos");
                case Kind.Chemistry:
                    return Count(n, "Chemistry ready", $"{n} chemistry stations ready", "Química pronta", $"{n} estações de química prontas");
                case Kind.Cauldron:
                    return Count(n, "Cauldron ready", $"{n} cauldrons ready", "Caldeirão pronto", $"{n} caldeirões prontos");
                case Kind.Rack:
                    return Count(n, "Drying rack ready", $"{n} drying racks ready", "Varal pronto", $"{n} varais prontos");
                case Kind.Plant:
                    return Count(n, "Plant ready to harvest", $"{n} plants ready to harvest", "Planta pronta pra colher", $"{n} plantas prontas pra colher");
                case Kind.Mushroom:
                    return Count(n, "Mushrooms ready to harvest", $"{n} mushroom beds ready to harvest", "Cogumelos prontos pra colher", $"{n} canteiros prontos pra colher");
                case Kind.Packed:
                    return Count(n, "Packed product waiting", $"Packed product in {n} stations", "Produto embalado esperando", $"Produto embalado em {n} estações");
                case Kind.Brick:
                    return Count(n, "Bricks waiting", $"Bricks in {n} presses", "Tijolos esperando", $"Tijolos em {n} prensas");
                case Kind.Spawn:
                    return Count(n, "Mushroom spawn ready", $"{n} spawn stations ready", "Micélio pronto", $"{n} estações de micélio prontas");
                case Kind.Cash:
                    return Text.Pick($"{who} has {Text.Money(job.Money)} for you", $"{who} tem {Text.Money(job.Money)} pra vocês");
                case Kind.Stock:
                    return Text.Pick($"{who} is out of product", $"{who} tá sem produto");
                default:
                    return Text.Pick($"{who}: ready", $"{who}: pronto");
            }
        }

        private static string Lower(string line) => char.ToLowerInvariant(line[0]) + line.Substring(1);

        // These begin with the name of an employee or a dealer, which keeps its capital.
        private static string InSentence(Job job) => job.Kind is Kind.Pay or Kind.Home or Kind.Work or Kind.Cash or Kind.Stock ? Say(job) : Lower(Say(job));

        private static string DetailOf(Job job)
        {
            switch (job.Kind)
            {
                case Kind.Pay:
                    return job.Count == 1 ? Text.Pick("Wage: ", "Salário: ") + Text.Money(job.Money) : $"{List(job.Names, 0)} · {Text.Money(job.Money)}";
                case Kind.Home:
                    return job.Count == 1 ? null : List(job.Names, 0);
                case Kind.Work:
                    return NetworkSingleton<EmployeeManager>.InstanceExists ? Text.Display(NetworkSingleton<EmployeeManager>.Instance.GetWorkIssueString(job.Issue)) : null;
                case Kind.Name:
                    return Text.Pick("Somebody has to pick one", "Alguém precisa escolher um nome");
                case Kind.Other:
                    return List(job.Names, 1);
                case Kind.Cash:
                case Kind.Stock:
                    return null;
                default:
                    return List(job.Names, 0);
            }
        }

        private static string List(List<string> names, int from)
        {
            const int shown = 3;
            var few = new List<string>();
            for (int i = from; i < names.Count && few.Count < shown; i++)
                few.Add(Ui.Safe(names[i]));
            int more = names.Count - from - few.Count;
            return string.Join(", ", few) + (more > 0 ? Text.Pick($" and {more} more", $" e mais {more}") : "");
        }

        // ---- On the map ----

        private static bool IsIn(Place place) => place != null && Player.Local != null && place.DoBoundsContainPoint(Player.Local.transform.position);

        private static Vector3 Nearest(Job job, out float away)
        {
            Vector3 best = job.Spots[0], me = Player.Local != null ? Player.Local.transform.position : best;
            away = float.MaxValue;
            foreach (Vector3 spot in job.Spots)
            {
                float d = Vector3.Distance(spot, me);
                if (d < away)
                {
                    away = d;
                    best = spot;
                }
            }
            return best;
        }

        private static void Point(string key, Job job)
        {
            Vector3 spot = Nearest(job, out _) + Vector3.up;
            if (Pointed.TryGetValue(key, out Vector3 before) && Vector3.Distance(before, spot) < NearEnough && Team.IsMarked(Marker + key))
                return;
            Pointed[key] = spot;
            Team.Mark(Marker + key, spot, Team.ColorOf(Net.LocalName), Letter, Say(job));
        }

        private static void Unpoint(string key)
        {
            Pointed.Remove(key);
            Team.Unmark(Marker + key);
        }

        private static void ToggleSpot(Job job)
        {
            bool off = _spot == job.Key && Team.IsMarked(SpotMarker);
            Team.Unmark(SpotMarker);
            _spot = off ? "" : job.Key;
            if (!off)
                Team.Mark(SpotMarker, Nearest(job, out _) + Vector3.up, Color.white, Letter, Say(job), SpotSeconds);
        }

        // ---- Who does what ----

        private static void Take(string key, bool leave)
        {
            Claims.Set(key, leave ? "" : Net.LocalName);
            // Pressed just now, so it is not one of the old ones.
            FromLastTime.Remove(key);
        }

        private static void OnClaim(string key, string owner, string by)
        {
            if (!key.StartsWith(Prefix))
                return;
            Missing.Remove(key);
            if (owner.Length == 0)
            {
                Taken.Remove(key);
                FromLastTime.Remove(key);
            }
            else
            {
                Taken[key] = Time.unscaledTime;
                // The host's notes bring back what somebody meant to do in an earlier session.
                if (JobScan.SinceLoad < OldClaimSeconds)
                    FromLastTime.Add(key);
            }

            if (owner == Net.LocalName)
            {
                Mine[key] = 0;
                Job job = JobScan.Find(key);
                if (job != null)
                    Point(key, job);
                if (_spot == key)
                    Team.Unmark(SpotMarker);
            }
            else if (Mine.Remove(key))
            {
                Unpoint(key);
                Job job = JobScan.Find(key);
                if (owner.Length > 0 && job != null)
                    Feed.System(Text.Pick($"{Ui.Name(owner)} took over: {InSentence(job)}", $"{Ui.Name(owner)} assumiu: {InSentence(job)}"));
            }
            Panel.Refresh();
        }

        // Only the host asks this.
        private static bool StillWanted(string key)
        {
            float now = Time.unscaledTime;
            if (FromLastTime.Contains(key) || !Peers.IsHere(Claims.OwnerOf(key)))
                return false;
            if (Taken.TryGetValue(key, out float at) && now - at > ClaimSeconds)
                return false;
            // The other PCs see small things a little earlier or later than this one.
            if (JobScan.DoneAt < 0f || JobScan.SinceWake < SettleSeconds || JobScan.Find(key) != null)
            {
                Missing.Remove(key);
                return true;
            }
            if (!Missing.TryGetValue(key, out float since))
                Missing[key] = since = now;
            return now - since < GoneSeconds;
        }

        private static void AfterLook()
        {
            foreach (string key in new List<string>(Mine.Keys))
            {
                Job job = JobScan.Find(key);
                if (job != null)
                {
                    Mine[key] = 0;
                    Point(key, job);
                }
                else if (JobScan.SinceWake > SettleSeconds)
                {
                    Unpoint(key);
                    if (++Mine[key] >= LooksBeforeGone)
                        Claims.Set(key, "");
                }
            }
            if (_spot.Length > 0 && JobScan.Find(_spot) == null)
            {
                Team.Unmark(SpotMarker);
                _spot = "";
            }

            if (_notices.Value && JobScan.SinceLoad > QuietAfterLoad && JobScan.SinceWake > QuietAfterWake)
                foreach (string key in JobScan.Fresh)
                    if (IsBatch(key) && !IsIn(JobScan.Find(key)?.Place))
                        ToTell.Add(key);
        }

        // ---- Notices ----

        private static bool IsBatch(string key)
        {
            Kind? kind = JobScan.Find(key)?.Kind;
            return kind == Kind.Name || kind == Kind.Mix || kind == Kind.Oven || kind == Kind.Chemistry;
        }

        private static void Tell()
        {
            var places = new Dictionary<string, List<string>>();
            foreach (string key in ToTell)
            {
                // Somebody may have been there in the meantime.
                Job job = JobScan.Find(key);
                if (job == null)
                    continue;
                string place = Text.Display(job.PlaceName);
                if (!places.TryGetValue(place, out List<string> list))
                    places[place] = list = new List<string>();
                list.Add(Lower(Say(job)));
            }
            ToTell.Clear();
            if (places.Count == 0)
                return;
            _nextNotice = Time.unscaledTime + NoticeSeconds;
            var lines = new List<string>();
            foreach (KeyValuePair<string, List<string>> p in places)
                lines.Add($"{p.Key}: {string.Join(", ", p.Value)}");
            Feed.System(string.Join("\n", lines));
        }
    }
}
