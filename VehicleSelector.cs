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
        public int[] Mods = new int[ModSlots];
    }

    readonly Dictionary<string, Saved> slots = new Dictionary<string, Saved>();
    readonly Dictionary<string, Vehicle> spawned = new Dictionary<string, Vehicle>();

    Blip marker;
    string markerOwner;
    int nextMarker;
    readonly Dictionary<int, int> hidden = new Dictionary<int, int>();

    string savePath;
    bool useHorn = true;
    int holdMs = 2000;

    int holdStart = -1;
    bool latched;
    string active;
    bool pending;
    int nextTry, tries;

    public VehicleSelector()
    {
        savePath = Path.Combine(BaseDirectory, "VehicleSelector.save");
        LoadConfig(Path.Combine(BaseDirectory, "VehicleSelector.ini"));
        LoadSlots();
        Interval = 0;
        Tick += OnTick;
        Aborted += (sender, e) => ClearMarker();
    }

    void OnTick(object sender, EventArgs e)
    {
        try { Update(); }
        catch (Exception ex)
        {
            Show("VehicleSelector error: " + ex.Message);
            pending = false;
        }
    }

    void Update()
    {
        if (Game.IsLoading || !Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) ||
            Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS))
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
            pending = slots.ContainsKey(who);
            tries = 0;
            nextTry = Game.GameTime + 2000;
            holdStart = -1;
        }

        HandleHold(ped, who);

        if (pending && Game.GameTime >= nextTry) Restore(ped, who);

        if (Game.GameTime >= nextMarker)
        {
            nextMarker = Game.GameTime + 500;
            UpdateMarker(ped, who);
        }
    }

    // Puts a map icon on the saved car and hides the game's own personal vehicle icon.
    void UpdateMarker(Ped ped, string who)
    {
        Vehicle car;
        if (!spawned.TryGetValue(who, out car) || car == null || !car.Exists() || car.IsDead)
        {
            ClearMarker();
            return;
        }

        if (marker == null || !marker.Exists() || markerOwner != who)
        {
            if (marker != null && marker.Exists()) marker.Delete();
            marker = car.AddBlip();
            marker.Sprite = BlipSprite.PersonalVehicleCar;
            marker.Color = who == "Michael" ? BlipColor.Michael :
                           who == "Trevor" ? BlipColor.Trevor : BlipColor.Franklin;
            marker.Name = who + "'s vehicle";
            markerOwner = who;
        }
        else if (marker.Entity == null || marker.Entity.Handle != car.Handle)
        {
            marker.Delete();
            marker = null;
            return;
        }

        // Like the normal personal car, no icon while you are sitting in it.
        marker.Alpha = ped.CurrentVehicle != null && ped.CurrentVehicle.Handle == car.Handle ? 0 : 255;

        foreach (Blip other in World.GetAllBlips(new[] { BlipSprite.PersonalVehicleCar, BlipSprite.PersonalVehicleBike }))
        {
            if (other.Handle == marker.Handle || other.Alpha == 0) continue;
            hidden[other.Handle] = other.Alpha;
            other.Alpha = 0;
        }
    }

    void ClearMarker()
    {
        if (marker != null && marker.Exists()) marker.Delete();
        marker = null;
        if (hidden.Count == 0) return;

        foreach (Blip other in World.GetAllBlips(new[] { BlipSprite.PersonalVehicleCar, BlipSprite.PersonalVehicleBike }))
        {
            int alpha;
            if (hidden.TryGetValue(other.Handle, out alpha)) other.Alpha = alpha;
        }
        hidden.Clear();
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

        Saved s = Capture(v);
        Saved old;
        bool had = slots.TryGetValue(who, out old);
        slots[who] = s;
        try { WriteSlots(); }
        catch
        {
            if (had) slots[who] = old; else slots.Remove(who);
            throw;
        }
        v.IsPersistent = true;
        spawned[who] = v;
        pending = false;
        Show("Vehicle saved for " + who + ".");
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

    void Restore(Ped ped, string who)
    {
        nextTry = Game.GameTime + 3000;
        if (!Game.Player.CanControlCharacter) return;

        Vehicle old;
        if (spawned.TryGetValue(who, out old) && old != null && old.Exists() && !old.IsDead)
        {
            if (old.Position.DistanceTo(ped.Position) < 200f) { pending = false; return; }
        }

        // Wait until the player is on foot and outdoors.
        if (ped.IsInVehicle()) return;
        if (Function.Call<int>(Hash.GET_INTERIOR_FROM_ENTITY, ped.Handle) != 0) return;

        Saved s = slots[who];
        Model model = new Model(s.Model);
        if (!model.IsInCdImage || !model.IsVehicle)
        {
            Show(who + "'s saved vehicle is not available in this game.");
            pending = false;
            return;
        }

        Vector3 near = ped.Position + ped.ForwardVector * 6f;
        OutputArgument outPos = new OutputArgument(), outHeading = new OutputArgument();
        bool found = Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
            near.X, near.Y, near.Z, outPos, outHeading, 1, 3f, 0f);
        Vector3 pos = found ? outPos.GetResult<Vector3>() : near;
        if (pos.DistanceTo(ped.Position) > 100f) return;

        Vehicle v = null;
        if (model.Request(1000)) v = World.CreateVehicle(model, pos, found ? outHeading.GetResult<float>() : ped.Heading);
        model.MarkAsNoLongerNeeded();

        if (v == null || !v.Exists())
        {
            if (++tries >= 3) { pending = false; Show("Could not spawn " + who + "'s vehicle."); }
            return;
        }

        if (old != null && old.Exists() && old != ped.CurrentVehicle) old.Delete();
        v.PlaceOnGround();
        Apply(v, s);
        v.IsPersistent = true;
        spawned[who] = v;
        pending = false;
        Show(who + "'s vehicle is nearby.");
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
            lines.Add(pair.Key + "|" + numbers + "|" + string.Join(",", s.Mods) + "|" + s.Plate.Replace("|", ""));
        }
        string temp = savePath + ".tmp";
        File.WriteAllLines(temp, lines.ToArray());
        File.Copy(temp, savePath, true);
        File.Delete(temp);
    }

    void LoadSlots()
    {
        if (!File.Exists(savePath)) return;
        foreach (string line in File.ReadAllLines(savePath))
        {
            try
            {
                string[] p = line.Split('|');
                if (p.Length != 10) continue;
                Saved s = new Saved();
                int[] n = new int[7];
                for (int i = 0; i < 7; i++) n[i] = int.Parse(p[i + 1], CultureInfo.InvariantCulture);
                s.Model = n[0]; s.Primary = n[1]; s.Secondary = n[2]; s.Pearl = n[3];
                s.Rim = n[4]; s.WheelType = n[5]; s.Tint = n[6];
                string[] mods = p[8].Split(',');
                for (int i = 0; i < ModSlots; i++) s.Mods[i] = int.Parse(mods[i], CultureInfo.InvariantCulture);
                s.Plate = p[9];
                slots[p[0]] = s;
            }
            catch (Exception) { /* skip a damaged line, keep the other slots */ }
        }
    }
}
