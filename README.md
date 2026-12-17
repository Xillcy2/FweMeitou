# Wasteland Expedition Port (Meitou)

A Meitou code mod that brings the code parts of "Fallout: Wasteland Expedition" (Steam Workshop
[3855662295](https://steamcommunity.com/sharedfiles/filedetails/?id=3855662295), by ReinOufer) to
[Meitou](https://github.com/VlcekM/MeitouClient): power armour you climb into, the Vertibird (flare, flights,
door gun, can be shot down), laser beams and the original's sounds; since 1.4 also the minigun's and gatling laser's
heavy-gun clips (read from the original's T45Pilot-placement.dll at run time), spinning barrels, laser kills turning
to ash, the original's texts in English and its item pictures. Not made or endorsed by ReinOufer.

Steam Workshop: [3857373646](https://steamcommunity.com/sharedfiles/filedetails/?id=3857373646).

It holds none of the original's files: the original must be enabled above this mod, and its models,
skeleton and sounds are read from the original's Workshop folder while the game runs.

Needs the newest Meitou (built and tested on 0.33.0). Player notes: `README.txt`.

## Build

```
dotnet build -c Release -p:GameDir=<folder holding MeitouClient.dll>
```

The mod folder is written to `dist/FweMeitou`. `FweMeitouCheck` holds the offline checks
(`dotnet run -c Release --project FweMeitouCheck all --original=<the original's folder>`).
