using System;
using System.Collections.Generic;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.EntityFramework;
using Il2CppScheduleOne.ItemFramework;
using Il2CppScheduleOne.Management;
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.PlayerTasks;
using Il2CppScheduleOne.UI.Items;
using Il2CppScheduleOne.UI.Stations;
using UnityEngine;

namespace S1CoopTalk
{
    /// <summary>
    /// Helping at a station another player works at: filling it up from the pockets and carrying off what is done. The
    /// station stays with the one working. Only the game that already writes to a slot does so for the helper too, so the
    /// two never change the same slot at the same moment.
    /// </summary>
    public static class Station
    {
        private const string TabName = "Station", FetchType = "ftc", RefuseType = "ftn", LineType = "stl";
        private const float LookWithin = 3f, WorkWithin = 5f, UnusedGrace = 1.5f, SearchEvery = 0.5f, PropertySize = 80f, WorkerWidth = 0.25f;
        // The game lets a player use something from up to 4 m away, measured to its edge.
        private const float StandWithin = 6f;

        private enum Kind { None, Packaging, BrickPress, Mixer, MixerMk2, LabOven, Chemistry, Cauldron, DryingRack }

        private static BuildableItem _station;
        private static Kind _kind;
        private static string _worker = "";
        private static float _unusedSince = -1f, _nextSearch;
        private static readonly List<(Player worker, BuildableItem station, Kind kind)> Workplaces = new List<(Player, BuildableItem, Kind)>();

        public static void Install()
        {
            Ledger.PlaceInStation = Place;
            Wire.On(FetchType, OnFetch);
            Wire.On(RefuseType, (from, body) => Feed.System(Text.Pick("That's not possible right now", "Agora não dá")));
            Wire.On(LineType, OnLine);
            Reach.Add(0, LookAtStation);
            Reach.Add(2, LookAtWorker);
            Repairs.Patch(typeof(LabOvenCanvas), nameof(LabOvenCanvas.BeginTask), typeof(Station), prefix: nameof(BeforeOvenTask), postfix: nameof(AfterOvenTask));
        }

        public static void Reset()
        {
            _station = null;
            _worker = "";
            _unusedSince = -1f;
            Workplaces.Clear();
        }

        public static void Tick()
        {
            if (_station == null && _worker.Length == 0)
                return;
            if (!Panel.IsOpen || Panel.OpenTab != TabName)
            {
                Reset();
                return;
            }
            // Between the station's screen and the work itself nobody uses it for a moment.
            Player worker = _station != null && !_station.IsDestroyed ? UserOf(_station) : null;
            bool used = worker != null && worker.PlayerName == _worker && Near(_station, worker, StandWithin);
            _unusedSince = used ? -1f : _unusedSince < 0f ? Time.unscaledTime : _unusedSince;
            if (_station == null || _station.IsDestroyed || (!used && Time.unscaledTime - _unusedSince > UnusedGrace) || !Near(_station, Player.Local, WorkWithin))
            {
                Panel.Close();
                Reset();
            }
        }

        // ---- Finding it ----

        private static Kind KindOf(BuildableItem b) =>
            b == null ? Kind.None
            : b.TryCast<PackagingStation>() != null ? Kind.Packaging
            : b.TryCast<BrickPress>() != null ? Kind.BrickPress
            : b.TryCast<MixingStationMk2>() != null ? Kind.MixerMk2
            : b.TryCast<MixingStation>() != null ? Kind.Mixer
            : b.TryCast<LabOven>() != null ? Kind.LabOven
            : b.TryCast<ChemistryStation>() != null ? Kind.Chemistry
            : b.TryCast<Cauldron>() != null ? Kind.Cauldron
            : b.TryCast<DryingRack>() != null ? Kind.DryingRack
            : Kind.None;

        private static Player UserOf(BuildableItem b)
        {
            IUsable usable = b.TryCast<IUsable>();
            return usable != null && usable.PlayerUserObject != null ? usable.PlayerUserObject.GetComponent<Player>() : null;
        }

        private static bool UsedByEmployee(BuildableItem b) => b.TryCast<IUsable>()?.NPCUserObject != null;

        private static bool Near(BuildableItem b, Player p, float within) => Vector3.Distance(b.transform.position, p.transform.position) < within;

        private static BuildableItem Find(int objectId)
        {
            foreach (Il2CppScheduleOne.Property.Property property in Il2CppScheduleOne.Property.Property.Properties)
                foreach (BuildableItem b in property.BuildableItems)
                    if (b != null && !b.IsDestroyed && b.IsSpawned && b.ObjectId == objectId)
                        return b;
            return null;
        }

        // Where the others work. The game notes it on the station only, so those around each of them are asked.
        private static void FindWorkplaces()
        {
            if (Time.unscaledTime < _nextSearch)
                return;
            _nextSearch = Time.unscaledTime + SearchEvery;
            Workplaces.Clear();
            foreach (Player p in Peers.Others())
            {
                if (!Wire.Ready(p.PlayerName) || Peers.DistanceTo(p) > StandWithin)
                    continue;
                foreach (Il2CppScheduleOne.Property.Property property in Il2CppScheduleOne.Property.Property.Properties)
                {
                    Il2CppSystem.Collections.Generic.List<BuildableItem> items = property.BuildableItems;
                    // One look at the first thing is enough to leave out every building that is somewhere else.
                    if (items.Count == 0 || (items[0] != null && !Near(items[0], p, PropertySize)))
                        continue;
                    foreach (BuildableItem b in items)
                    {
                        if (b == null || b.IsDestroyed || !Near(b, p, StandWithin))
                            continue;
                        Kind kind = KindOf(b);
                        if (kind != Kind.None && UserOf(b) == p)
                            Workplaces.Add((p, b, kind));
                    }
                }
            }
        }

        private static Reach.Target LookAtStation()
        {
            FindWorkplaces();
            foreach ((Player worker, BuildableItem station, Kind kind) w in Workplaces)
                if (StillThere(w.worker, w.station) && LooksAtBox(w.station, w.worker))
                    return TargetFor(w.worker, w.station, w.kind, w.station.transform, MiddleOf(w.station) - w.station.transform.position);
            return null;
        }

        // The one working hides much of the station, so looking at them counts too. With something in the hand that means
        // giving, which is asked before this.
        private static Reach.Target LookAtWorker()
        {
            foreach ((Player worker, BuildableItem station, Kind kind) w in Workplaces)
                if (StillThere(w.worker, w.station) && Near(w.station, Player.Local, WorkWithin) && Reach.LooksAt(w.worker, LookWithin))
                    return TargetFor(w.worker, w.station, w.kind, w.worker.transform, Reach.Chest);
            return null;
        }

        private static bool StillThere(Player worker, BuildableItem b) => worker != null && b != null && !b.IsDestroyed && UserOf(b) == worker;

        private static Reach.Target TargetFor(Player worker, BuildableItem b, Kind kind, Transform at, Vector3 offset) => new Reach.Target
        {
            Key = "station:" + b.ObjectId,
            Label = Text.Pick("Help", "Ajudar"),
            At = at,
            Offset = offset,
            Go = () => Open(b, kind, worker.PlayerName),
        };

        private static Vector3 MiddleOf(BuildableItem b) => b.BoundingCollider.transform.TransformPoint(b.BoundingCollider.center);

        // The collider itself is not always switched on, its measures are always there.
        private static bool LooksAtBox(BuildableItem b, Player worker)
        {
            if (b.BoundingCollider == null)
                return false;
            Transform eyes = PlayerSingleton<PlayerCamera>.Instance.transform, box = b.BoundingCollider.transform;
            var ray = new Ray(box.InverseTransformPoint(eyes.position), box.InverseTransformVector(eyes.forward));
            if (!new Bounds(b.BoundingCollider.center, b.BoundingCollider.size).IntersectRay(ray, out float along))
                return false;
            Vector3 point = box.TransformPoint(ray.GetPoint(Mathf.Max(0f, along)));
            float distance = Vector3.Distance(eyes.position, point);
            bool workerInFront = Reach.LooksAt(worker, distance, WorkerWidth);
            return distance <= LookWithin && !workerInFront && Reach.Sees(point, b);
        }

        // ---- The list ----

        private static void Open(BuildableItem b, Kind kind, string worker)
        {
            if (!Peers.Check(worker))
                return;
            _station = b;
            _kind = kind;
            _worker = worker;
            _unusedSince = -1f;
            Panel.Open(new List<Panel.Tab>
            {
                new Panel.Tab
                {
                    Name = TabName,
                    Title = () => Text.Pick("Helping ", "Ajudando ") + Ui.Safe(_worker),
                    Rows = Rows,
                    Empty = () => Text.Pick("Nothing here", "Nada aqui"),
                },
            });
        }

        private static List<Panel.Row> Rows()
        {
            var rows = new List<Panel.Row>();
            ITransitEntity slots = _station != null && !_station.IsDestroyed ? _station.TryCast<ITransitEntity>() : null;
            if (slots == null)
                return rows;

            rows.Add(new Panel.Row { Heading = true, Text = Text.Pick("In the station", "Na estação") });
            for (int i = 0; i < slots.OutputSlots.Count; i++)
            {
                ItemSlot slot = slots.OutputSlots[i];
                if (slot.ItemInstance == null || slot.Quantity <= 0)
                    continue;
                int index = i;
                bool free = !slot.IsLocked && !slot.IsRemovalLocked;
                rows.Add(new Panel.Row
                {
                    Key = "out" + i, Text = Ledger.NameOf(slot.ItemInstance), Right = slot.Quantity + "×", Icon = slot.ItemInstance.Icon,
                    Detail = free ? Text.Pick("done", "pronto") : Text.Pick("reserved", "reservado"),
                    ConfirmLabel = Text.Pick("take all", "pegar tudo"), Confirm = free ? () => Fetch(index, int.MaxValue) : null,
                    SecondLabel = Text.Pick("take 1", "pegar 1"), Second = free ? () => Fetch(index, 1) : null,
                });
            }
            for (int i = 0; i < slots.InputSlots.Count; i++)
            {
                ItemSlot slot = slots.InputSlots[i];
                bool empty = slot.ItemInstance == null || slot.Quantity <= 0;
                rows.Add(new Panel.Row
                {
                    Key = "in" + i, Text = empty ? Text.Pick("Empty", "Vazio") : Ledger.NameOf(slot.ItemInstance), Right = empty ? "" : slot.Quantity + "×",
                    Icon = empty ? null : slot.ItemInstance.Icon,
                });
            }

            bool heading = false;
            Il2CppSystem.Collections.Generic.List<HotbarSlot> pockets = PlayerSingleton<PlayerInventory>.Instance.hotbarSlots;
            for (int i = 0; i < pockets.Count; i++)
            {
                HotbarSlot pocket = pockets[i];
                if (!Bag.CanGive(pocket) || Room(_station, _kind, pocket.ItemInstance) <= 0)
                    continue;
                if (!heading)
                    rows.Add(new Panel.Row { Heading = true, Text = Text.Pick("From your pockets", "Dos seus bolsos") });
                heading = true;
                rows.Add(new Panel.Row
                {
                    Key = "my" + i, Text = Ledger.NameOf(pocket.ItemInstance), Right = pocket.Quantity + "×", Icon = pocket.ItemInstance.Icon,
                    ConfirmLabel = Text.Pick("put in", "colocar"), Confirm = () => Insert(pocket, int.MaxValue),
                    SecondLabel = Text.Pick("put 1", "colocar 1"), Second = () => Insert(pocket, 1),
                });
            }
            return rows;
        }

        // ---- What goes in ----

        private static int RoomIn(BuildableItem b, Kind kind, ItemSlot slot, ItemInstance item)
        {
            if (slot.IsLocked || slot.IsAddLocked || (kind == Kind.Cauldron && !SameQuality(b, item)))
                return 0;
            return Math.Max(0, slot.GetCapacityForItem(item, false));
        }

        // One cook has one quality, so a helper does not mix leaves of another one into somebody's work.
        private static bool SameQuality(BuildableItem b, ItemInstance item)
        {
            QualityItemInstance leaf = item.TryCast<QualityItemInstance>();
            if (leaf != null)
                foreach (ItemSlot slot in b.TryCast<Cauldron>().IngredientSlots)
                {
                    QualityItemInstance there = slot.ItemInstance?.TryCast<QualityItemInstance>();
                    if (there != null && there.Quality != leaf.Quality)
                        return false;
                }
            return true;
        }

        /// <summary>
        /// The slots this item goes into, stacks of the same first. An empty slot counts once, except where the station
        /// wants the same thing in several.
        /// </summary>
        private static List<ItemSlot> SlotsFor(BuildableItem b, Kind kind, ItemInstance item)
        {
            var stacks = new List<ItemSlot>();
            var empty = new List<ItemSlot>();
            bool there = false;
            Il2CppSystem.Collections.Generic.List<ItemSlot> inputs = b.TryCast<ITransitEntity>().InputSlots;
            for (int i = 0; i < inputs.Count; i++)
            {
                there |= inputs[i].ItemInstance != null && Ledger.Same(inputs[i], item);
                if (RoomIn(b, kind, inputs[i], item) > 0)
                    (inputs[i].ItemInstance != null ? stacks : empty).Add(inputs[i]);
            }
            if (kind == Kind.BrickPress || kind == Kind.Cauldron)
                stacks.AddRange(empty);
            else if (!there && empty.Count > 0)
                stacks.Add(empty[0]);
            return stacks;
        }

        private static int Room(BuildableItem b, Kind kind, ItemInstance item)
        {
            int room = 0;
            foreach (ItemSlot slot in SlotsFor(b, kind, item))
                room += RoomIn(b, kind, slot, item);
            return room;
        }

        private static void Insert(HotbarSlot pocket, int amount)
        {
            if (_station == null || !Bag.CanGive(pocket) || !Wire.Ready(_worker))
                return;
            ItemInstance item = pocket.ItemInstance;
            amount = Math.Min(amount, Math.Min(pocket.Quantity, Room(_station, _kind, item)));
            if (amount <= 0)
                return;
            var parcel = new Ledger.Parcel
            {
                Id = Ledger.NewId(), From = Net.LocalName, Source = Player.Local.PlayerCode, Target = Ledger.World, Via = _worker, Station = _station.ObjectId,
                Item = Bag.ToText(item, amount),
            };
            parcel.Amount = Bag.Take(pocket, amount);
            if (parcel.Amount <= 0)
                return;
            Ledger.Send(parcel, took =>
            {
                if (took >= 0 && took < parcel.Amount)
                    Feed.System(Text.Pick("The station can't take that right now", "Não dá pra colocar isso agora"));
            });
        }

        // On the PC of the one working, for a helper.
        private static int Place(Ledger.Parcel p)
        {
            BuildableItem b = Find(p.Station);
            Kind kind = KindOf(b);
            ItemInstance item = Bag.FromText(p.Item);
            Player user = b != null ? UserOf(b) : null;
            if (kind == Kind.None || item == null || (user != null && !user.IsLocalPlayer) || UsedByEmployee(b) || !Near(b, Player.Local, StandWithin))
                return 0;

            bool working = Singleton<TaskManager>.Instance.IsTaskActive;
            if (working && (kind == Kind.Mixer || kind == Kind.Chemistry || kind == Kind.LabOven))
                return 0;
            if (kind == Kind.Packaging && IsUnpacking(b))
                return 0;
            int left = p.Amount;
            try
            {
                foreach (ItemSlot slot in SlotsFor(b, kind, item))
                {
                    // What the work in hand is about must not change under it.
                    if (left <= 0 || (working && slot.ItemInstance == null))
                        continue;
                    int before = slot.Quantity, fits = Math.Min(left, RoomIn(b, kind, slot, item));
                    if (slot.ItemInstance == null)
                        slot.SetStoredItem(item.GetCopy(fits), false);
                    else
                        slot.ChangeQuantity(fits, false);
                    left -= slot.Quantity - before;
                }
            }
            catch (Exception e)
            {
                Mod.Log.Error("Filling a station: " + e);
            }
            int placed = p.Amount - left;
            if (placed > 0)
                Say(p.From, true, placed, item);
            return placed;
        }

        private static bool IsUnpacking(BuildableItem b)
        {
            PackagingStationCanvas canvas = Singleton<PackagingStationCanvas>.Instance;
            return canvas != null && canvas.Station != null && canvas.Station.ObjectId == b.ObjectId && canvas.CurrentMode == PackagingStation.EMode.Unpackage;
        }

        // ---- What comes out ----

        /// <summary>Finished work of these is put into the slot by the game of the one working, the rest by the host.</summary>
        private static bool WorkerWrites(Kind kind) => kind == Kind.Packaging || kind == Kind.BrickPress || kind == Kind.LabOven;

        private static void Fetch(int index, int amount)
        {
            ITransitEntity slots = _station != null ? _station.TryCast<ITransitEntity>() : null;
            if (slots == null || index >= slots.OutputSlots.Count || slots.OutputSlots[index].ItemInstance == null)
                return;
            ItemSlot slot = slots.OutputSlots[index];
            amount = Math.Min(amount, Math.Min(slot.Quantity, Bag.RoomFor(slot.ItemInstance)));
            if (amount <= 0)
            {
                Feed.System(Text.Pick("Your hands are full", "Suas mãos tão cheias"));
                return;
            }
            string who = WorkerWrites(_kind) ? _worker : Wire.Host;
            if (Wire.Ready(who == Wire.Host && Il2CppFishNet.InstanceFinder.IsServer ? Net.LocalName : who))
                Wire.Send(who, FetchType, $"{_station.ObjectId}\n{index}\n{amount}\n{slot.ItemInstance.ID}");
        }

        private static void OnFetch(string from, string body)
        {
            string[] f = body.Split('\n');
            Player helper = Peers.Find(from);
            if (helper == null || f.Length < 4 || !int.TryParse(f[0], out int id) || !int.TryParse(f[1], out int index) || !int.TryParse(f[2], out int amount) || amount <= 0)
                return;
            BuildableItem b = Find(id);
            Kind kind = KindOf(b);
            Player worker = b != null ? UserOf(b) : null;
            ITransitEntity slots = kind != Kind.None ? b.TryCast<ITransitEntity>() : null;
            ItemSlot slot = slots != null && index >= 0 && index < slots.OutputSlots.Count ? slots.OutputSlots[index] : null;
            if (slot == null || worker == null || (WorkerWrites(kind) && !worker.IsLocalPlayer) || slot.ItemInstance == null || slot.ItemInstance.ID != f[3]
                || slot.IsLocked || slot.IsRemovalLocked || slot.Quantity <= 0 || IsDragged(slot)
                // While unpacking, this slot holds what is being worked on.
                || (kind == Kind.Packaging && IsUnpacking(b)))
            {
                Wire.Send(from, RefuseType, "");
                return;
            }
            ItemInstance item = slot.ItemInstance.GetCopy(Math.Min(amount, slot.Quantity));
            var parcel = new Ledger.Parcel
            {
                Id = Ledger.NewId(), From = from, Source = Ledger.World, Via = Net.LocalName, Target = helper.PlayerCode, Station = id,
                Item = Bag.ToText(item, item.Quantity),
            };
            parcel.Amount = Bag.Take(slot, amount);
            if (parcel.Amount <= 0)
                return;
            Ledger.Send(parcel);
            if (worker.IsLocalPlayer)
                Say(from, false, parcel.Amount, item);
            else
                Wire.Send(worker.PlayerName, LineType, from + "\n" + parcel.Amount + "\n" + parcel.Item);
        }

        private static bool IsDragged(ItemSlot slot)
        {
            ItemUIManager drag = Singleton<ItemUIManager>.InstanceExists ? Singleton<ItemUIManager>.Instance : null;
            return drag != null && drag.IsCurrentlyDragging && drag.draggedSlot != null && drag.draggedSlot.assignedSlot != null && drag.draggedSlot.assignedSlot.Pointer == slot.Pointer;
        }

        private static void OnLine(string from, string body)
        {
            string[] f = body.Split('\n', 3);
            if (f.Length == 3 && int.TryParse(f[1], out int amount))
                Say(f[0], false, amount, Bag.FromText(f[2]));
        }

        private static void Say(string helper, bool put, int amount, ItemInstance item)
        {
            string who = Ui.Name(helper), what = $"{amount}× {Ledger.NameOf(item)}";
            Feed.System(put ? Text.Pick($"{who} put in {what}", $"{who} colocou {what}") : Text.Pick($"{who} took {what}", $"{who} pegou {what}"));
        }

        // ---- The oven ----

        // Pouring a liquid takes it out of the slot on this PC only. The host kept the old amount, so a guest got one
        // back for free, or lost one when they stopped half-way.
        private static void BeforeOvenTask(LabOvenCanvas __instance, out (LabOven oven, int amount) __state) =>
            __state = (__instance.Oven, __instance.Oven != null ? __instance.Oven.IngredientSlot.Quantity : 0);

        private static void AfterOvenTask((LabOven oven, int amount) __state)
        {
            ItemSlot slot = __state.oven != null ? __state.oven.IngredientSlot : null;
            if (slot != null && slot.ItemInstance != null && slot.Quantity != __state.amount)
                __state.oven.SetItemSlotQuantity(slot.SlotIndex, slot.Quantity);
        }
    }
}
