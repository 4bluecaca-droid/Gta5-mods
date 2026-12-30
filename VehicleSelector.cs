using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.Input;

public class VehicleSelector : Script
{
    const int ModSlots = 49;

    class Saved
    {
        public int Model, Primary, Secondary, Pearl, Rim, WheelType, Tint;
        public string Plate = "";
        public bool HasHome;
        public Vector3 Home;
        public float Heading;
        public int[] Mods = new int[ModSlots];
    }

    readonly Dictionary<string, Saved> slots = new Dictionary<string, Saved>();
    readonly Dictionary<string, Vehicle> spawned = new Dictionary<string, Vehicle>();

    readonly Dictionary<string, Blip> markers = new Dictionary<string, Blip>();
    int nextMarker;
    readonly Dictionary<int, int> hidden = new Dictionary<int, int>();

    string savePath;
    bool useHorn = true;
    int holdMs = 2000;

    int holdStart = -1;
    bool latched;
    string active;
    int nextCheck, nextSwap;

    public VehicleSelector()
    {
        savePath = Path.Combine(BaseDirectory, "VehicleSelector.save");
        LoadConfig(Path.Combine(BaseDirectory, "VehicleSelector.ini"));
        LoadSlots();
        Interval = 0;
        Tick += OnTick;
        Aborted += (sender, e) => ClearMarkers();
    }

    void OnTick(object sender, EventArgs e)
    {
        try { Update(); }
        catch (Exception ex)
        {
            Show("VehicleSelector error: " + ex.Message);
        }
    }

    void Update()
    {
        if (Game.IsLoading) { active = null; holdStart = -1; return; }

        bool switching = !Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) ||
                         Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS);

        // Runs during the switch too, so the original car is swapped before you see it.
        if (switching || Game.GameTime >= nextSwap)
        {
            nextSwap = Game.GameTime + 100;
            SwapOriginalCars();
        }

        if (switching)
        {
            active = null;
            holdStart = -1;
            return;
        }

        Ped ped = Game.Player.Character;
        if (ped == null || !ped.Exists() || ped.IsDead) { active = null; return; }

        string who = Who(ped);
        if (who == null) return;

        if (who != active)
        {
            active = who;
            nextCheck = Game.GameTime + 2000;
            holdStart = -1;
        }

        HandleHold(ped, who);

        if (Game.GameTime >= nextCheck)
        {
            nextCheck = Game.GameTime + 1000;
            KeepAtHome(ped, who);
            if (who == "Franklin") KeepAtHome(ped, "FranklinBike");
        }

        if (Game.GameTime >= nextMarker)
        {
            nextMarker = Game.GameTime + 500;
            UpdateMarkers(ped, who);
        }
    }

    static string Owner(string slot) { return slot == "FranklinBike" ? "Franklin" : slot; }

    static BlipSprite IconFor(string slot)
    {
        return slot == "FranklinBike" ? BlipSprite.PersonalVehicleBike : BlipSprite.PersonalVehicleCar;
    }

    // Map icons for the saved car and bike. Only the matching original icon is hidden.
    void UpdateMarkers(Ped ped, string who)
    {
        foreach (string slot in new[] { "Franklin", "FranklinBike", "Michael", "Trevor" })
        {
            Vehicle car;
            bool show = Owner(slot) == who && spawned.TryGetValue(slot, out car) &&
                        car != null && car.Exists() && !car.IsDead;
            Blip marker;
            markers.TryGetValue(slot, out marker);

            if (!show)
            {
                if (marker != null && marker.Exists()) marker.Delete();
                markers.Remove(slot);
                continue;
            }

            car = spawned[slot];
            if (marker == null || !marker.Exists() || marker.Entity == null || marker.Entity.Handle != car.Handle)
            {
                if (marker != null && marker.Exists()) marker.Delete();
                marker = car.AddBlip();
                marker.Sprite = IconFor(slot);
                marker.Color = who == "Michael" ? BlipColor.Michael :
                               who == "Trevor" ? BlipColor.Trevor : BlipColor.Franklin;
                marker.Name = who + (slot == "FranklinBike" ? "'s bike" : "'s vehicle");
                markers[slot] = marker;
            }

            // No icon while you are sitting on it.
            marker.Alpha = ped.CurrentVehicle != null && ped.CurrentVehicle.Handle == car.Handle ? 0 : 255;
        }

        HideOriginalIcons(who, BlipSprite.PersonalVehicleCar, markers.ContainsKey(who));
        HideOriginalIcons(who, BlipSprite.PersonalVehicleBike, who == "Franklin" && markers.ContainsKey("FranklinBike"));
    }

    void HideOriginalIcons(string who, BlipSprite sprite, bool hide)
    {
        foreach (Blip other in World.GetAllBlips(new[] { sprite }))
        {
            bool ours = false;
            foreach (Blip marker in markers.Values)
                if (marker.Handle == other.Handle) ours = true;
            if (ours) continue;

            int alpha;
            if (hide && other.Alpha != 0)
            {
                hidden[other.Handle] = other.Alpha;
                other.Alpha = 0;
            }
            else if (!hide && hidden.TryGetValue(other.Handle, out alpha))
            {
                other.Alpha = alpha;
                hidden.Remove(other.Handle);
            }
        }
    }

    void ClearMarkers()
    {
        foreach (Blip marker in markers.Values)
            if (marker != null && marker.Exists()) marker.Delete();
        markers.Clear();
        HideOriginalIcons("", BlipSprite.PersonalVehicleCar, false);
        HideOriginalIcons("", BlipSprite.PersonalVehicleBike, false);
    }

    static string Who(Ped ped)
    {
        int h = ped.Model.Hash;
        if (h == unchecked((int)PedHash.Franklin)) return "Franklin";
        if (h == unchecked((int)PedHash.Michael)) return "Michael";
        if (h == unchecked((int)PedHash.Trevor)) return "Trevor";
        return null;
    }

    void HandleHold(Ped ped, string who)
    {
        Vehicle v = ped.CurrentVehicle;
        bool stopped = v != null && v.Exists() && v.Speed < 1f;
        bool down = useHorn && stopped &&
                    Controls.IsControlPressed(ControlType.PlayerControl, ControlAction.VehicleHorn);

        if (!down) { holdStart = -1; latched = false; return; }
        if (latched) return;

        if (holdStart < 0) holdStart = Game.GameTime;
        if (Game.GameTime - holdStart < holdMs) return;

        latched = true;
        if (v == null || !v.Exists()) { Show("Sit in a vehicle first."); return; }

        int hash = v.Model.Hash;
        bool bike = Function.Call<bool>(Hash.IS_THIS_MODEL_A_BIKE, hash) ||
                    Function.Call<bool>(Hash.IS_THIS_MODEL_A_BICYCLE, hash);
        if (bike && who != "Franklin") { Show("Only Franklin can save a bike."); return; }
        string slot = bike ? "FranklinBike" : who;

        Saved s = Capture(v);
        Saved old;
        bool had = slots.TryGetValue(slot, out old);
        if (had && old.HasHome)
        {
            // Picking a different car keeps the original car's parking spot.
            s.Home = old.Home;
            s.Heading = old.Heading;
            s.HasHome = true;
        }
        slots[slot] = s;
        try { WriteSlots(); }
        catch
        {
            if (had) slots[slot] = old; else slots.Remove(slot);
            throw;
        }
        v.IsPersistent = true;
        Vehicle previous;
        if (spawned.TryGetValue(slot, out previous) && previous != null && previous.Exists() &&
            previous.Handle != v.Handle) previous.Delete();
        spawned[slot] = v;
        Show((bike ? "Bike" : "Car") + " saved for " + who + ".");
    }

    Saved Capture(Vehicle v)
    {
        int h = v.Handle;
        Saved s = new Saved();
        s.Model = v.Model.Hash;

        OutputArgument a = new OutputArgument(), b = new OutputArgument();
        Function.Call(Hash.GET_VEHICLE_COLOURS, h, a, b);
        s.Primary = a.GetResult<int>();
        s.Secondary = b.GetResult<int>();

        OutputArgument c = new OutputArgument(), d = new OutputArgument();
        Function.Call(Hash.GET_VEHICLE_EXTRA_COLOURS, h, c, d);
        s.Pearl = c.GetResult<int>();
        s.Rim = d.GetResult<int>();

        s.Plate = Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, h) ?? "";

        Function.Call(Hash.SET_VEHICLE_MOD_KIT, h, 0);
        s.WheelType = Function.Call<int>(Hash.GET_VEHICLE_WHEEL_TYPE, h);
        s.Tint = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, h);
        for (int i = 0; i < ModSlots; i++)
        {
            if (IsToggle(i))
                s.Mods[i] = Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, h, i) ? 1 : 0;
            else
                s.Mods[i] = Function.Call<int>(Hash.GET_VEHICLE_MOD, h, i);
        }
        return s;
    }

    static bool IsToggle(int i) { return i >= 17 && i <= 22; }

    static void Apply(Vehicle v, Saved s)
    {
        int h = v.Handle;
        Function.Call(Hash.SET_VEHICLE_MOD_KIT, h, 0);
        Function.Call(Hash.SET_VEHICLE_WHEEL_TYPE, h, s.WheelType);
        for (int i = 0; i < ModSlots; i++)
        {
            if (IsToggle(i))
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, h, i, s.Mods[i] == 1);
            else if (s.Mods[i] >= 0)
                Function.Call(Hash.SET_VEHICLE_MOD, h, i, s.Mods[i], false);
        }
        Function.Call(Hash.SET_VEHICLE_COLOURS, h, s.Primary, s.Secondary);
        Function.Call(Hash.SET_VEHICLE_EXTRA_COLOURS, h, s.Pearl, s.Rim);
        Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, h, s.Tint);
        Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT, h, s.Plate);
    }

    // The saved car lives at its parking space, like the game's own personal car.
    void KeepAtHome(Ped ped, string who)
    {
        Saved s;
        if (!slots.TryGetValue(who, out s) || !s.HasHome || !Game.Player.CanControlCharacter) return;

        Vehicle car;
        spawned.TryGetValue(who, out car);
        if (car != null && car.Exists())
        {
            Vehicle current = ped.CurrentVehicle;
            bool sittingInIt = current != null && current.Handle == car.Handle;
            float away = car.Position.DistanceTo(ped.Position);

            // Left far behind or wrecked: remove it so that it returns home.
            if (!sittingInIt && (away > 250f || (car.IsDead && away > 40f)))
            {
                car.Delete();
                car = null;
            }
        }
        else car = null;

        if (s.Home.DistanceTo(ped.Position) > 150f) return;

        if (car != null) return;

        Model model = new Model(s.Model);
        if (!model.IsInCdImage || !model.IsVehicle) return;

        Vehicle v = null;
        if (model.Request(1000)) v = World.CreateVehicle(model, s.Home, s.Heading);
        if (v == null || !v.Exists()) return;

        Apply(v, s);
        v.IsPersistent = true;
        spawned[who] = v;
    }

    static string[] OriginalModels(string who)
    {
        if (who == "Franklin") return new[] { "buffalo2" };
        if (who == "FranklinBike") return new[] { "bagger" };
        if (who == "Michael") return new[] { "tailgater" };
        return new[] { "bodhi2" };
    }

    // Whenever the game parks an original car, put the chosen car in its place.
    void SwapOriginalCars()
    {
        if (slots.Count == 0) return;
        Vehicle[] all = null;

        foreach (string who in new List<string>(slots.Keys))
        {
            Saved s = slots[who];
            Model mine = new Model(s.Model);
            if (!mine.IsInCdImage || !mine.IsVehicle) continue;
            mine.Request(); // kept loaded so the swap is instant

            if (all == null) all = World.GetAllVehicles();
            foreach (Vehicle other in all)
            {
                if (!IsOriginalCar(other, who)) continue;

                // Hide it at once, even if the new car needs another moment to load.
                Function.Call(Hash.SET_ENTITY_VISIBLE, other.Handle, false, false);
                if (!mine.IsLoaded) continue;

                Vector3 spot = other.Position;
                float heading = other.Heading;
                other.IsPersistent = true;
                other.Delete();

                if (!s.HasHome || s.Home.DistanceTo(spot) > 1f)
                {
                    s.Home = spot;
                    s.Heading = heading;
                    s.HasHome = true;
                    WriteSlots();
                }
                ParkAt(who, s, mine);
            }
        }
    }

    bool IsOriginalCar(Vehicle car, string who)
    {
        if (car == null || !car.Exists()) return false;

        foreach (Vehicle ours in spawned.Values)
            if (ours != null && ours.Exists() && ours.Handle == car.Handle) return false;

        // Ignore traffic and anything being driven.
        if (!Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, car.Handle)) return false;
        if (car.Driver != null || car.Speed > 0.5f) return false;
        Vehicle current = Game.Player.Character.CurrentVehicle;
        if (current != null && current.Handle == car.Handle) return false;

        foreach (string name in OriginalModels(who))
            if (car.Model.Hash == new Model(name).Hash) return true;
        return false;
    }

    void ParkAt(string who, Saved s, Model model)
    {
        Vehicle car;
        if (spawned.TryGetValue(who, out car) && car != null && car.Exists() && !car.IsDead)
        {
            Ped ped = Game.Player.Character;
            Vehicle current = ped.CurrentVehicle;
            bool inUse = (current != null && current.Handle == car.Handle) ||
                         (active == Owner(who) && car.Position.DistanceTo(ped.Position) < 100f);
            if (!inUse)
            {
                car.Position = s.Home;
                car.Heading = s.Heading;
            }
            return;
        }

        if (car != null && car.Exists()) car.Delete();
        Vehicle v = World.CreateVehicle(model, s.Home, s.Heading);
        if (v == null || !v.Exists()) return;
        Apply(v, s);
        v.IsPersistent = true;
        spawned[who] = v;
    }

    static void Show(string text) { GTA.UI.Notification.PostTicker(text, false, true); }

    void LoadConfig(string path)
    {
        if (!File.Exists(path)) return;
        foreach (string line in File.ReadAllLines(path))
        {
            string[] p = line.Split('=');
            if (p.Length != 2) continue;
            string name = p[0].Trim(), value = p[1].Trim();
            bool flag; int n;
            if (name == "UseHorn" && bool.TryParse(value, out flag)) useHorn = flag;
            else if (name == "HoldMs" && int.TryParse(value, out n)) holdMs = Math.Max(500, n);
        }
    }

    // One line per character: Name|model|primary|secondary|pearl|rim|wheel|tint|mods|plate
    void WriteSlots()
    {
        List<string> lines = new List<string>();
        foreach (KeyValuePair<string, Saved> pair in slots)
        {
            Saved s = pair.Value;
            string numbers = string.Join("|", new[] { s.Model, s.Primary, s.Secondary, s.Pearl, s.Rim, s.WheelType, s.Tint });
            lines.Add(pair.Key + "|" + numbers + "|" + string.Join(",", s.Mods) + "|" + s.Plate.Replace("|", "") +
                      "|" + Text(s.Home.X) + "|" + Text(s.Home.Y) + "|" + Text(s.Home.Z) + "|" + Text(s.Heading));
        }
        string temp = savePath + ".tmp";
        File.WriteAllLines(temp, lines.ToArray());
        File.Copy(temp, savePath, true);
        File.Delete(temp);
    }

    static string Text(float value) { return value.ToString("R", CultureInfo.InvariantCulture); }

    static float Number(string text) { return float.Parse(text, CultureInfo.InvariantCulture); }

    void LoadSlots()
    {
        if (!File.Exists(savePath)) return;
        foreach (string line in File.ReadAllLines(savePath))
        {
            try
            {
                string[] p = line.Split('|');
                if (p.Length != 10 && p.Length != 14) continue;
                Saved s = new Saved();
                int[] n = new int[7];
                for (int i = 0; i < 7; i++) n[i] = int.Parse(p[i + 1], CultureInfo.InvariantCulture);
                s.Model = n[0]; s.Primary = n[1]; s.Secondary = n[2]; s.Pearl = n[3];
                s.Rim = n[4]; s.WheelType = n[5]; s.Tint = n[6];
                string[] mods = p[8].Split(',');
                for (int i = 0; i < ModSlots; i++) s.Mods[i] = int.Parse(mods[i], CultureInfo.InvariantCulture);
                s.Plate = p[9];
                if (p.Length == 14)
                {
                    s.Home = new Vector3(Number(p[10]), Number(p[11]), Number(p[12]));
                    s.Heading = Number(p[13]);
                    s.HasHome = true;
                }
                slots[p[0]] = s;
            }
            catch (Exception) { /* skip a damaged line, keep the other slots */ }
        }
    }
}
