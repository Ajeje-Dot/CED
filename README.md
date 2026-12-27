# C.E.D. - Cave Explorer Drone

*Your new friend. He sees... he feels?*

A small drone for Torpedia that looks into caves before your crew does. A sailor flies it from a console aboard. It lights up the cave, clears the fog, and shows you which veins are worth a dive.

Version 1.1.5. Made for Torpedia 0.1.6091 and [TorpediaML](https://github.com/NitroEvil/TorpediaML) 0.6.0. It works well with [DiveDeep](https://github.com/Ajeje-Dot/DiveDeep), which makes the sea much deeper.

## How to use it

1. Build a **C.E.D. Console** inside (1x2, wired) and a **C.E.D. Bay** outside, right under the hull. Run a power cable into the hull block above the bay, or into the room above that hull.
2. Make a **drone** at a bench.
3. Select a sailor in a diving suit, let them pick up the drone, then right-click the bay and dock it.
4. Have a sailor operate the console and **keep them selected**: the keys go to the drone.

| Key | |
|---|---|
| R | Leave the bay, or dock again (within 4 m, nothing in between) |
| WASD | Fly |
| Q | Detach the cable. The bay reels it in |
| Alt | Hide or show the keys beside the drone |

While you fly you can still give orders such as Harvest (H): mark what the drone has found, and the sailor stays at the console.

## The drones

**The Mk I sees, the Mk II feels.**

| | Mk I | Mk II | Mk II Titanium |
|---|---|---|---|
| For | coast and shelf | deep water | the deepest caves |
| Battery off the cable | 2:06 | 2:38 | 3:30 |
| Speed | 5 m/s | 6 m/s | 6 m/s |
| Sight ahead / around | 10 / 5 m | 8 / 4 m | 8 / 4 m |
| Recognises a vein within | 10 m | 8 m | 8 m |
| Light | 100% | 60% | 60% |
| Sonar | - | 25 m | 30 m |
| Bench | Advanced Crafting Bench | Advanced Crafting Bench | Fabricator |
| Made of | 4 Steel, 1 Electronics, 1 Glass, 2 Wire | **Mk I**, 4 Alloys, 2 Electronics, 2 Glass | **Mk II**, 6 Advanced Alloys, 3 Electronics |

**Veins:** when the drone passes by a vein, with no rock in between, that vein alone comes out of the fog, with its name: Iron, Nickel, Coal. Veins of a kind within 8 metres share one name. The names come back while the Harvest order (H) is in use, so you can mark only what you need. A name turns green when all the veins it stands for are marked.

The **sonar** pings every 2 seconds. It draws the walls it reaches in blue and marks minerals, only where no rock is in between. It does not tell which mineral it is, and it does not clear the fog: you have to go and look. A **yellow dot** has never been seen, a **yellow ring** has been seen and left there, however far the drone is now, a **green dot** is marked to be mined: on the way back you can tell what you missed.

| | Console | Bay Mk I | Bay Mk II |
|---|---|---|---|
| Cable | - | 80 m | 120 m |
| Power | 2 kW | 0 to 5 kW | 0 to 5 kW |
| Made of | 4 Steel, 2 Steel Screws, 1 Electronics, 2 Wire | 6 Steel, 4 Steel Screws, 5 Wire | 8 Alloys, 1 Electronics, 6 Wire |

Any drone fits any bay.

## Sharks and giant squid

- One that sees the drone **may attack it**: 40% of the times, decided once for each meeting. The others swim by.
- Hammerheads and orcas decide as a school, and send two at most.
- A Mk II outruns reef sharks and giant squid, and often hammerheads. Nothing outruns a great white or an orca: look for a rock.
- The text beside the drone warns you about two seconds before the charge.
- **Bites take his hull**, the green number beside him: 15% for a reef shark, a hammerhead or a giant squid, 25% for an orca, 35% for a great white. At most one every 3 seconds. After three bites a creature has had enough of metal.
- **The bay mends him** when it has power: about 90 seconds from nothing.
- A shark sees half as far behind its back.
- **Behind a rock** they lose it. **In its bay** it is safe.
- With no hull left the drone goes dark and **sinks**, also on its cable. It is never destroyed: bring him home.
- **The sonar can be heard.** Sharks and giant squid within one and a half times its reach hurry to see what is pinging, and you are told. It only calls those already around.
- The kraken and the peaceful creatures do not care.

## Good to know

- **On the cable** the battery charges. The cable bends around rocks, and its real length counts.
- **Off the cable** the drone lives on its battery, with warnings at 50% and 20%.
- **Battery empty, or no hull left:** he sinks to the bottom and waits there. Send a sailor to pick him up, then dock him in the bay as you did the first time.
- **Leaving the area** with the drone off its cable loses it for good.
- **Bay without power:** the drone does not charge, and on the cable it uses its own battery.
- The light in the dome shows the battery: blue charging, green, yellow, red.
- Saving with the drone out works.
- The cable passes behind your own vessel instead of bending around it.
- **Before you remove the mod**, throw the drones in a Trash Can, then demolish the console and the bay. Back up your save.

Cable, battery, speed, light, the distance at which veins are recognised, strength of the bites and the chance of an attack (0 for never) can be changed in the mod settings.

## Other mods

Not tested with every mod out there. If another mod changes the same part of the game, this one warns you. Please report it with the REPORT line from your `TorpediaML.log`.

## Install

Unpack the download into `Documents\My Games\Torpedia\Mods`, start the game with `TorpediaML.exe` and turn on **C.E.D.**

To build it yourself, extract the game references with `TorpediaML.exe --extract-refs <folder>` and run `compila.ps1`.

## Credits

By ajeje, under the MIT License. I'm not a programmer: this mod exists thanks to Claude (Anthropic's AI). We made it as a tandem: Claude handled the coding, I did the design and the beta testing.
