# Draft aircraft profiles

This folder holds profiles that the design team has not confirmed. It is NOT packaged: no build rule copies it
to the output, the installer or the update zip. Do not ship a profile from here until it is confirmed.

To use a draft for local testing, copy a profile folder (for example ecobra) to <data folder>\dhh-aircraft\<id>\.
To ship a confirmed profile, move it to DHH\dhh-aircraft\<id>\ (that path is packaged).

When a confirmed eCobra profile ships in DHH\dhh-aircraft\ again, remove the block in Program.CleanupFiles that deletes
<RunningDir>\dhh-aircraft\ecobra, or every launch will delete it.
