using System;
using System.Collections.Generic;
using System.Diagnostics;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Economy;
using Il2CppScheduleOne.Employees;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.GameTime;
using Il2CppScheduleOne.Growing;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Management;
using Il2CppScheduleOne.NPCs;
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.StationFramework;
using UnityEngine;
using Place = Il2CppScheduleOne.Property.Property;

namespace S1CoopTalk
{
    /// <summary>
    /// Goes through the places the players own, a little every frame, and notes what needs a person. Each PC looks at its
    /// own copy of the world: everything read here is the same for all players, also in places far away.
    /// </summary>
    public static class JobScan
    {
        /// <summary>What can be waiting, the most urgent first.</summary>
        public enum Kind { Pay, Dry, DryBed, Name, Mix, Oven, Chemistry, Cauldron, Rack, Plant, Mushroom, Work, Packed, Brick, Spawn, Other, Home, Cash, Stock }

        /// <summary>Everything of one kind in one place, or one person with a problem.</summary>
        public sealed class Job
        {
            /// <summary>The same on every PC.</summary>
            public string Key;
            public Kind Kind;
            /// <summary>Null for dealers, who are out in the city.</summary>
            public Place Place;
            public string PlaceCode = "", PlaceName = "";
            public int Count, Units;
            public float Money;
            public Sprite Icon;
            public EWorkIssue Issue;
            public readonly List<string> Names = new List<string>();
            public readonly List<Vector3> Spots = new List<Vector3>();
        }

        private enum What { Nothing, Mixer, Rack, Oven, Chemistry, Cauldron, Packing, Press, SpawnStation, Pot, Bed, Unknown }

        private sealed class Track
        {
            public What What;
            public Il2CppObjectBase Thing;
            public int Pass;
            public float RunningSince = -1f, WaitingSince = -1f, DrySince = -1f;
        }

        private struct Reason
        {
            public float First, Last;
        }

        private const string Prefix = "j:";
        private const float LoadWait = 25f, WakeWait = 10f, OverdueSeconds = 600f, BatchSeconds = 60f, DrySlack = 0.05f, WetAgain = 0.1f, ReasonSeconds = 5f;
        private const int NamesKept = 3, MaxFailures = 20;

        // What an employee can complain about that somebody has to fix, the most useful one first. Pay and lockers have their own lines.
        private static readonly EWorkIssue[] Fixable =
        {
            EWorkIssue.NoSoilForEmptyPots, EWorkIssue.NoSeedsForSowing, EWorkIssue.NoShroomSpawnForBeds, EWorkIssue.NoDestinationForHarvestedPlant,
            EWorkIssue.NoDestinationForHarvestedMushrooms, EWorkIssue.NoStationsAssigned, EWorkIssue.NoStationsOrRoutesAssigned,
            EWorkIssue.NoTrashCansAssigned, EWorkIssue.NothingAssigned,
        };

        private static readonly Dictionary<IntPtr, Track> Tracks = new Dictionary<IntPtr, Track>();
        private static readonly Dictionary<(IntPtr, EWorkIssue), Reason> Reasons = new Dictionary<(IntPtr, EWorkIssue), Reason>();
        private static readonly Dictionary<IntPtr, ItemDefinition> Harvests = new Dictionary<IntPtr, ItemDefinition>();

        // The pass that is under way.
        private static Dictionary<string, Job> _found;
        private static List<string> _fresh, _unpaid;
        private static List<float> _dryIn;
        private static int _mixers, _racks;
        private static int _pass, _stage, _place, _index, _failures;
        private static Place _here;
        private static string _hereCode, _hereName;

        private static float _wanted = float.MaxValue, _nextPass, _loadedAt = -1f, _awakeAt = -1f, _now;
        private static bool _complained;

        /// <summary>The result of the last complete look, not sorted.</summary>
        public static Dictionary<string, Job> Jobs { get; private set; } = new Dictionary<string, Job>();

        /// <summary>Keys of batches that were running for a while and have just finished.</summary>
        public static List<string> Fresh { get; private set; } = new List<string>();

        /// <summary>Employees whose locker does not hold the next wage.</summary>
        public static List<string> Unpaid { get; private set; } = new List<string>();

        /// <summary>Game minutes until each growing plant that nobody waters runs dry.</summary>
        public static List<float> DryIn { get; private set; } = new List<float>();

        public static int EmptyMixers { get; private set; }
        public static int EmptyRacks { get; private set; }

        /// <summary>When the last complete look ended, or -1 before the first one.</summary>
        public static float DoneAt { get; private set; } = -1f;

        /// <summary>Seconds since the world was loaded, and since then or the last night. Right after both much changes by itself.</summary>
        public static float SinceLoad => _loadedAt < 0f ? 0f : Time.unscaledTime - _loadedAt;
        public static float SinceWake => _awakeAt < 0f ? 0f : Time.unscaledTime - _awakeAt;

        /// <summary>Raised after every complete look.</summary>
        public static event Action Passed;

        public static void Install()
        {
            Repairs.Patch(typeof(Employee), "RpcLogic___SubmitNoWorkReason", typeof(JobScan), postfix: nameof(OnReason));
        }

        public static void Reset()
        {
            Tracks.Clear();
            Reasons.Clear();
            Harvests.Clear();
            Jobs = new Dictionary<string, Job>();
            Fresh = new List<string>();
            Unpaid = new List<string>();
            DryIn = new List<float>();
            EmptyMixers = EmptyRacks = 0;
            DoneAt = _loadedAt = _awakeAt = -1f;
            _wanted = float.MaxValue;
            _found = null;
        }

        /// <summary>Asked again every frame by whoever needs the result. The shortest wish counts.</summary>
        public static void Keep(float everySeconds) => _wanted = Mathf.Min(_wanted, everySeconds);

        /// <summary>Starts a new look right away, for a screen that just opened.</summary>
        public static void Hurry() => _nextPass = 0f;

        public static Job Find(string key) => Jobs.TryGetValue(key, out Job job) ? job : null;

        // An employee repeats the reason on every tick, so this only remembers it.
        private static void OnReason(Employee __instance, EWorkIssue __0)
        {
            try
            {
                (IntPtr, EWorkIssue) key = (__instance.Pointer, __0);
                float now = Time.unscaledTime;
                if (!Reasons.TryGetValue(key, out Reason r) || now - r.Last > ReasonHold)
                    r.First = now;
                r.Last = now;
                Reasons[key] = r;
            }
            catch (Exception e)
            {
                Sync.Note("Employee's reason: " + e.Message);
            }
        }

        private static float ReasonHold => Mathf.Max(ReasonSeconds, TimeManager.TickDuration * 2.5f);

        public static void Tick()
        {
            float every = _wanted;
            _wanted = float.MaxValue;
            _now = Time.unscaledTime;
            if (!Peers.WorldReady)
            {
                _loadedAt = _awakeAt = -1f;
                _found = null;
                return;
            }
            if (_loadedAt < 0f)
                _loadedAt = _awakeAt = _now;
            if (NetworkSingleton<SleepController>.InstanceExists && NetworkSingleton<SleepController>.Instance.IsSleepInProgress)
            {
                _awakeAt = _now;
                _found = null;
                return;
            }

            if (_found == null)
            {
                if (every == float.MaxValue || _now < _nextPass)
                    return;
                Begin(every);
            }
            long end = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2500;
            while (Next())
                if (Stopwatch.GetTimestamp() > end)
                    return;
            Publish();
        }

        private static void Begin(float every)
        {
            _nextPass = _now + every;
            _found = new Dictionary<string, Job>();
            _fresh = new List<string>();
            _unpaid = new List<string>();
            _dryIn = new List<float>();
            _mixers = _racks = 0;
            _stage = _place = _index = _failures = 0;
            _here = null;
            _pass++;
        }

        private static void Publish()
        {
            Jobs = _found;
            Fresh = _fresh;
            Unpaid = _unpaid;
            DryIn = _dryIn;
            EmptyMixers = _mixers;
            EmptyRacks = _racks;
            DoneAt = _now;
            _found = null;

            List<IntPtr> gone = null;
            foreach (KeyValuePair<IntPtr, Track> t in Tracks)
                if (t.Value.Pass != _pass)
                    (gone ??= new List<IntPtr>()).Add(t.Key);
            if (gone != null)
                foreach (IntPtr p in gone)
                    Tracks.Remove(p);
            Parts.Raise(Passed);
        }

        // One thing at a time. The lists can change between two frames, so they are read again every time.
        private static bool Next()
        {
            try
            {
                switch (_stage)
                {
                    case 0:
                        if (NextThing())
                            return true;
                        break;
                    case 1:
                        if (_now - _loadedAt > LoadWait && _now - _awakeAt > WakeWait && NextPerson())
                            return true;
                        break;
                    case 2:
                        if (_now - _loadedAt > LoadWait && NextDealer())
                            return true;
                        break;
                    default:
                        return false;
                }
                _stage++;
                _index = 0;
            }
            catch (Exception e)
            {
                if (!_complained)
                    Mod.Log.Warning($"The job list skipped something: {e.Message}");
                _complained = true;
                return ++_failures < MaxFailures;
            }
            return true;
        }

        private static bool NextThing()
        {
            Il2CppSystem.Collections.Generic.List<Place> owned = Place.OwnedProperties;
            if (_here == null)
            {
                if (owned == null || _place >= owned.Count)
                    return false;
                _here = owned[_place++];
                _index = 0;
                if (_here == null)
                    return true;
                _hereCode = _here.PropertyCode;
                _hereName = _here.PropertyName;
            }
            Il2CppSystem.Collections.Generic.List<BuildableItem> things = _here.BuildableItems;
            if (things == null || _index >= things.Count)
                _here = null;
            else
                Look(things[_index++]);
            return true;
        }

        private static bool NextPerson()
        {
            EmployeeManager staff = NetworkSingleton<EmployeeManager>.InstanceExists ? NetworkSingleton<EmployeeManager>.Instance : null;
            if (staff == null || staff.AllEmployees == null || _index >= staff.AllEmployees.Count)
                return false;
            LookAt(staff.AllEmployees[_index++]);
            return true;
        }

        private static bool NextDealer()
        {
            Il2CppSystem.Collections.Generic.List<Dealer> dealers = Dealer.AllPlayerDealers;
            if (dealers == null || _index >= dealers.Count)
                return false;
            LookAt(dealers[_index++]);
            return true;
        }

        // ---- Stations and plants ----

        private static void Look(BuildableItem item)
        {
            if (item == null || item.IsDestroyed || !item.Initialized)
                return;
            if (!Tracks.TryGetValue(item.Pointer, out Track t))
                Tracks[item.Pointer] = t = Meet(item);
            t.Pass = _pass;
            switch (t.What)
            {
                case What.Mixer:
                    Mixer(t, (MixingStation)t.Thing);
                    break;
                case What.Rack:
                    Rack(t, (DryingRack)t.Thing);
                    break;
                case What.Oven:
                    Oven(t, (LabOven)t.Thing);
                    break;
                case What.Chemistry:
                    var chemistry = (ChemistryStation)t.Thing;
                    ChemistryStationConfiguration c = chemistry.stationConfiguration;
                    Output(t, Kind.Chemistry, chemistry, chemistry.OutputSlot, c?.AssignedChemist, c?.DestinationRoute, chemistry.CurrentCookOperation != null, chemistry.PlayerUserObject != null);
                    break;
                case What.Cauldron:
                    var cauldron = (Cauldron)t.Thing;
                    CauldronConfiguration b = cauldron.cauldronConfiguration;
                    Output(t, Kind.Cauldron, cauldron, cauldron.OutputSlot, b?.AssignedChemist, b?.DestinationRoute);
                    break;
                case What.Packing:
                    var packing = (PackagingStation)t.Thing;
                    PackagingStationConfiguration p = packing.stationConfiguration;
                    Output(t, Kind.Packed, packing, packing.OutputSlot, p?.AssignedPackager, p?.DestinationRoute);
                    break;
                case What.Press:
                    var press = (BrickPress)t.Thing;
                    BrickPressConfiguration r = press.stationConfiguration;
                    Output(t, Kind.Brick, press, press.OutputSlot, r?.AssignedPackager, r?.DestinationRoute);
                    break;
                case What.SpawnStation:
                    var spawn = (MushroomSpawnStation)t.Thing;
                    SpawnStationConfiguration s = spawn._stationConfiguration;
                    Output(t, Kind.Spawn, spawn, spawn.OutputSlot, s?.AssignedBotanist, s?.DestinationRoute);
                    break;
                case What.Pot:
                    Pot(t, (Pot)t.Thing);
                    break;
                case What.Bed:
                    Bed(t, (MushroomBed)t.Thing);
                    break;
                case What.Unknown:
                    Unknown(t, item, (ITransitEntity)t.Thing);
                    break;
            }
        }

        private static Track Meet(BuildableItem item)
        {
            var t = new Track();
            if ((t.Thing = item.TryCast<MixingStation>()) != null)
                t.What = What.Mixer;
            else if ((t.Thing = item.TryCast<DryingRack>()) != null)
                t.What = What.Rack;
            else if ((t.Thing = item.TryCast<LabOven>()) != null)
                t.What = What.Oven;
            else if ((t.Thing = item.TryCast<ChemistryStation>()) != null)
                t.What = What.Chemistry;
            else if ((t.Thing = item.TryCast<Cauldron>()) != null)
                t.What = What.Cauldron;
            else if ((t.Thing = item.TryCast<PackagingStation>()) != null)
                t.What = What.Packing;
            else if ((t.Thing = item.TryCast<BrickPress>()) != null)
                t.What = What.Press;
            else if ((t.Thing = item.TryCast<MushroomSpawnStation>()) != null)
                t.What = What.SpawnStation;
            else if ((t.Thing = item.TryCast<Pot>()) != null)
                t.What = What.Pot;
            else if ((t.Thing = item.TryCast<MushroomBed>()) != null)
                t.What = What.Bed;
            // A station that a later version of the game brings along still shows when something lies ready in it.
            else if (item.TryCast<PlaceableStorageEntity>() == null && item.TryCast<TrashContainerItem>() == null && item.TryCast<GrowContainer>() == null
                && (t.Thing = item.TryCast<ITransitEntity>()) != null)
                t.What = What.Unknown;
            // As long as this holds on to it, nothing else can turn up at the same address.
            t.Thing ??= item;
            return t;
        }

        private static void Mixer(Track t, MixingStation s)
        {
            MixingStationConfiguration plan = s.stationConfiguration;
            MixOperation mix = s.CurrentMixOperation;
            // A known mix goes to the output by itself. Only a new one stays inside until somebody gives it a name.
            if (mix != null && s.IsMixingDone)
            {
                Job job = Waiting(t, Kind.Name, false, s, s.PlayerUserObject != null);
                if (job != null && job.Icon == null)
                    job.Icon = Bag.IconOf(mix.ProductID);
                return;
            }
            Output(t, Kind.Mix, s, s.OutputSlot, plan?.AssignedChemist, plan?.DestinationRoute, mix != null, s.PlayerUserObject != null);
            if (mix == null && !Filled(s.OutputSlot) && !Filled(s.ProductSlot) && !Filled(s.MixerSlot) && !Works(plan?.AssignedChemist))
                _mixers++;
        }

        private static void Rack(Track t, DryingRack s)
        {
            DryingRackConfiguration plan = s.stationConfiguration;
            Output(t, Kind.Rack, s, s.OutputSlot, plan?.AssignedBotanist, plan?.DestinationRoute);
            if ((s.DryingOperations == null || s.DryingOperations.Count == 0) && !Filled(s.InputSlot) && !Filled(s.OutputSlot) && !Works(plan?.AssignedBotanist))
                _racks++;
        }

        private static void Oven(Track t, LabOven s)
        {
            LabOvenConfiguration plan = s.ovenConfiguration;
            OvenCookOperation cook = s.CurrentOperation;
            if (cook == null || !s.IsReadyForHarvest())
            {
                Output(t, Kind.Oven, s, s.OutputSlot, plan?.AssignedChemist, plan?.DestinationRoute, cook != null, s.PlayerUserObject != null);
                return;
            }
            Job job = Waiting(t, Kind.Oven, Works(plan?.AssignedChemist), s, s.PlayerUserObject != null);
            if (job != null)
                Add(job, cook.Product, 0);
        }

        private static void Output(Track t, Kind kind, BuildableItem station, ItemSlot slot, NPCField worker, TransitRoute route, bool running = false, bool used = false)
        {
            if (!Filled(slot))
            {
                t.WaitingSince = -1f;
                if (!running)
                    t.RunningSince = -1f;
                else if (t.RunningSince < 0f)
                    t.RunningSince = _now;
                return;
            }
            // An employee only empties a station that has somewhere to bring things.
            Job job = Waiting(t, kind, route != null && Works(worker), station, used);
            if (job != null)
                Add(job, slot.ItemInstance, slot.Quantity);
        }

        private static void Unknown(Track t, BuildableItem item, ITransitEntity s)
        {
            Il2CppSystem.Collections.Generic.List<ItemSlot> slots = s.OutputSlots;
            for (int i = 0; slots != null && i < slots.Count; i++)
                if (Filled(slots[i]))
                {
                    Job job = Waiting(t, Kind.Other, false, item, false);
                    Add(job, slots[i].ItemInstance, slots[i].Quantity);
                    return;
                }
            t.WaitingSince = -1f;
        }

        private static void Pot(Track t, Pot pot)
        {
            Plant plant = pot.Plant;
            if (plant == null)
            {
                t.WaitingSince = -1f;
                t.DrySince = -1f;
                return;
            }
            PotConfiguration plan = pot.potConfiguration;
            if (!plant.IsFullyGrown)
            {
                t.WaitingSince = -1f;
                Moisture(t, pot, 0f, Kind.Dry, "wateringcan", plan?.AssignedBotanist);
                return;
            }
            t.DrySince = -1f;
            Job job = Waiting(t, Kind.Plant, plan?.DestinationRoute != null && Works(plan.AssignedBotanist), pot, false);
            if (job != null)
                Add(job, HarvestOf(plant), plant.ActiveHarvestables != null ? plant.ActiveHarvestables.Count : 0);
        }

        private static void Bed(Track t, MushroomBed bed)
        {
            ShroomColony colony = bed.CurrentColony;
            if (colony == null)
            {
                t.WaitingSince = -1f;
                t.DrySince = -1f;
                return;
            }
            MushroomBedConfiguration plan = bed._configuration;
            if (!colony.IsFullyGrown)
            {
                t.WaitingSince = -1f;
                Moisture(t, bed, ShroomColony.MinSoilMoistureForGrowth, Kind.DryBed, "spraybottle", plan?.AssignedBotanist);
                return;
            }
            t.DrySince = -1f;
            Job job = Waiting(t, Kind.Mushroom, plan?.DestinationRoute != null && Works(plan.AssignedBotanist), bed, false);
            if (job != null)
                job.Units += colony.GrownMushroomCount;
        }

        // Every PC drains the soil on its own, so the line comes a little before the plant stops and goes well after.
        private static void Moisture(Track t, GrowContainer box, float limit, Kind kind, string tool, NPCField waterer)
        {
            bool handled = Works(waterer);
            float perMinute = box._moistureDrainPerHour / 60f;
            if (!handled && perMinute > 0f)
                _dryIn.Add(Mathf.Max(0f, box._currentMoistureAmount - limit * box.MoistureCapacity) / perMinute);
            if (box.NormalizedMoistureAmount > limit + DrySlack + (t.DrySince >= 0f ? WetAgain : 0f))
            {
                t.DrySince = -1f;
                return;
            }
            if (t.DrySince < 0f)
                t.DrySince = _now;
            if (handled && _now - t.DrySince < OverdueSeconds)
                return;
            Job job = JobFor(kind, box.transform.position);
            if (job.Icon == null)
                job.Icon = Bag.IconOf(tool);
        }

        private static ItemDefinition HarvestOf(Plant plant)
        {
            SeedDefinition seed = plant.SeedDefinition;
            if (seed == null)
                return null;
            if (!Harvests.TryGetValue(seed.Pointer, out ItemDefinition product))
                Harvests[seed.Pointer] = product = plant.GetHarvestedProduct(1)?.Definition;
            return product;
        }

        /// <returns>Null while an employee is about to take care of it.</returns>
        private static Job Waiting(Track t, Kind kind, bool handled, BuildableItem station, bool used)
        {
            bool started = t.WaitingSince < 0f;
            if (started)
                t.WaitingSince = _now;
            bool batch = t.RunningSince >= 0f && _now - t.RunningSince >= BatchSeconds;
            t.RunningSince = -1f;
            // When it still lies there much later, the employee is not getting it done.
            if (handled && _now - t.WaitingSince < OverdueSeconds)
                return null;
            Job job = JobFor(kind, station.transform.position);
            if (kind == Kind.Other)
                job.Names.Add(station.GetManagementName());
            if (started && batch && !used && !_fresh.Contains(job.Key))
                _fresh.Add(job.Key);
            return job;
        }

        private static bool Filled(ItemSlot slot) => slot != null && slot.ItemInstance != null && slot.Quantity > 0;

        private static bool Works(NPCField field)
        {
            NPC npc = field?.SelectedNPC;
            Employee e = npc != null ? npc.TryCast<Employee>() : null;
            return e != null && !e.Fired && e.PaidForToday && e.GetHome() != null;
        }

        // ---- People ----

        private static void LookAt(Employee e)
        {
            if (e == null || e.Fired || e.AssignedProperty == null)
                return;
            _here = e.AssignedProperty;
            _hereCode = _here.PropertyCode;
            _hereName = _here.PropertyName;
            try
            {
                EmployeeHome home = e.GetHome();
                if (home == null)
                {
                    Person(JobFor(Kind.Home, e.transform.position), e);
                    return;
                }
                float wage = e.DailyWage;
                bool funded = home.GetCashSum() >= wage;
                if (!funded)
                    _unpaid.Add(e.FirstName);
                if (!e.PaidForToday)
                {
                    if (!funded)
                    {
                        Job pay = JobFor(Kind.Pay, home.transform.position);
                        pay.Money += wage;
                        Person(pay, e);
                    }
                    return;
                }
                foreach (EWorkIssue issue in Fixable)
                    if (Reasons.TryGetValue((e.Pointer, issue), out Reason r) && _now - r.Last <= ReasonHold && _now - r.First >= ReasonSeconds)
                    {
                        Job stopped = JobFor(Kind.Work, e.transform.position, e.GUID.ToString());
                        stopped.Issue = issue;
                        Person(stopped, e);
                        return;
                    }
            }
            finally
            {
                _here = null;
            }
        }

        private static void Person(Job job, Employee e)
        {
            if (job.Icon == null)
                job.Icon = e.MugshotSprite;
            job.Names.Add(e.FirstName);
        }

        private static void LookAt(Dealer d)
        {
            if (d == null || !d.IsRecruited)
                return;
            _hereCode = _hereName = "";
            if (d.Cash >= Dealer.CASH_REMINDER_THRESHOLD)
                Seller(Kind.Cash, d).Money = d.Cash;
            if (d.AssignedCustomers != null && d.AssignedCustomers.Count > 0 && d.GetPackagedProductAmount() == 0)
                Seller(Kind.Stock, d);
        }

        private static Job Seller(Kind kind, Dealer d)
        {
            Job job = JobFor(kind, d.transform.position, d.ID);
            job.Icon = d.MugshotSprite;
            job.Names.Add(d.FirstName);
            return job;
        }

        // ---- Collecting ----

        private static Job JobFor(Kind kind, Vector3 where, string who = null)
        {
            string key = Prefix + (who ?? _hereCode) + ":" + kind.ToString().ToLowerInvariant();
            if (!_found.TryGetValue(key, out Job job))
                _found[key] = job = new Job { Key = key, Kind = kind, Place = _here, PlaceCode = _hereCode, PlaceName = _hereName };
            job.Count++;
            job.Spots.Add(where);
            return job;
        }

        private static void Add(Job job, ItemInstance item, int amount)
        {
            job.Units += amount;
            if (item == null)
                return;
            if (job.Icon == null)
                job.Icon = item.Icon;
            NameOnce(job, item.Name);
        }

        private static void Add(Job job, ItemDefinition item, int amount)
        {
            job.Units += amount;
            if (item == null)
                return;
            if (job.Icon == null)
                job.Icon = item.Icon;
            NameOnce(job, item.Name);
        }

        private static void NameOnce(Job job, string name)
        {
            if (job.Names.Count < NamesKept && !job.Names.Contains(name))
                job.Names.Add(name);
        }
    }
}
