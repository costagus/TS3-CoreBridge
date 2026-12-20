TS3 CoreBridge — SimFluidity v1.2
Simulation and routing improvements for The Sims 3 on Windows

BEFORE YOU START
Tested target: Windows x64, The Sims 3 patch 1.67.2.024037.
You need .NET 8 Runtime (x64) and Microsoft Visual C++ v14 (x86).
https://dotnet.microsoft.com/download/dotnet/8.0
https://aka.ms/vs/17/release/vc_redist.x86.exe

INSTALL IN THREE STEPS
1. Back up your saves, close the game and launcher, and extract the whole
   ZIP to a separate folder. Keep it for removal.
2. Double-click Install_SimFluidity.bat. Choose the base game and confirm
   the player folder that contains your Mods and Saves. Use an account
   with write access to Game\Bin. The game must be able to write its cache.
3. Start the game normally and try a copy of your save. Look for monoHook=1
   in Game\Bin\CoreBridgeCache\corebridge_native.log after the first launch.
   A missing log can indicate a loader, runtime or write-access problem.

COMPATIBILITY
Keep one ASI loader. Never replace version.dll, dinput8.dll or wininet.dll.
Setup skips the optional proxy for any of these DLLs, TS3Patch.asi,
ApexRadiance.asi or Sims3SettingsSetter.asi. With S3SS, use a shared x86
loader that runs both plug-ins. The optional proxy loads CoreBridge only.
S3SS coexistence has not been live-tested. Keep DXVK files in place.
Core mods such as NRaas ErrorTrap may change
assembly hashes and limit optimizations. Test your own mod combination.
Detecting an EA App, Steam or retail installation does not certify its build.
Setup stops at linked folders or junctions. If your folders are redirected,
review the actual destinations before using the manual option.

MANUAL OPTION
Copy the contents of Manual_Install\Game\Bin to the game's Game\Bin.
Keep the two small metadata files inside CoreBridge.Patcher\refs.
They are for the patcher only. Never put them directly in Game\Bin.
Copy Manual_Install\Mods\Packages\CoreBridge.Managed.package to the player
folder's Mods\Packages. If Mods\Resource.cfg is missing, copy the supplied
Manual_Install\Resource.cfg to Mods. Keep any existing configuration.
Read Manual_Install\Optional_ASI_Loader\READ_ME_FIRST.txt before using it.
Stop at any file conflict. Do not mix manual and automatic installations.

CONFIGURATION AND REMOVAL
All 18 optimizations ship on. With the game closed, back up and edit
Game\Bin\corebridge_patches.json in UTF-8 without BOM. Set a toggle to
false to disable it. To restore normal NPC sleep, set lowLodSleepTicks
to 0 AND lowLodSleepJitter to false. Keep revision 7 and the 24 probes.
Restart after edits. The first load rebuilds the cache.

Close the game and run Uninstall_SimFluidity.bat for automatic installs.
Keep Game\Bin\CoreBridge.SimFluidity.install.json until removal finishes.
Setup preserves changed files and shared mod settings. Review any warnings.
Manual installs have no receipt. Remove only the files you added, including
the optional proxy only if you supplied it. Leave saves and other mods alone.

Independent community mod. Not affiliated with or endorsed by EA.
