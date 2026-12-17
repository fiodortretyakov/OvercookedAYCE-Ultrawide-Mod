# Overcooked! 2 port

The same 32:9 fix as the AYCE mod (v3.13.0), ported to Overcooked! 2. Overcooked! 2 is Unity 2018.4 on Mono,
so the mod uses plain reflection instead of Il2CppInterop and builds as C# 5 with the .NET Framework compiler
that ships with Windows. No .NET SDK or .NET 6 runtime is needed.

1. Extract `MelonLoader.x64.zip` (0.7.3) into the game folder.
2. Run `.\build.ps1 -GameDir '<game folder>'`. It builds `bin\OC2_Ultrawide_Mod.dll` and copies it to `Mods\`.
3. Optional: copy `MelonPreferences.cfg` to `UserData\` (category `OC2UltrawideFix`, defaults 5120x1440 borderless).

Log: `MelonLoader\Latest.log`.
