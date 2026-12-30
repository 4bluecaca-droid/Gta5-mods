Vehicle Selector (SOURCE - not yet compiled or tested)

BUILD (works from a phone browser)
1. Create a private GitHub repository.
2. Add these files, keeping the folder paths. The workflow must be at
   .github/workflows/build.yml (create it with "Add file" if the upload skips it).
3. Check that lib/ScriptHookVDotNet3.dll (3.7.0.193, .NET 8) was uploaded too.
4. Open Actions > build. When it succeeds, download the VehicleSelector artifact.

INSTALL
Import VehicleSelector.dll under .NET Mods. VehicleSelector.ini is optional;
without it the same defaults apply. Leave HulkCops installed.

USE
Stop in a vehicle and hold the horn button for 2 seconds.
"Vehicle saved for <name>" confirms it. Releasing early cancels.
If Black Port lets you bind a touch button to the Left Arrow key, holding that
also works (set UseHorn=false to turn off the horn method).
The saved vehicle appears on a nearby road when you switch to that character
and are on foot outdoors.

SAVES
VehicleSelector.save, next to the DLL. Delete it to reset all three slots.
Whether the port keeps it across app restarts is untested.
