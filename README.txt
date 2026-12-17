WASTELAND EXPEDITION PORT - a code mod for Meitou (Kenshi)
==========================================================

Brings the code parts of "Fallout: Wasteland Expedition" (Steam Workshop 3855662295, by ReinOufer) to Meitou.
Meitou runs that mod's data as it is but ignores its RE_Kenshi plugins; this mod does their work with Meitou's
mod API. It holds none of the original's files: the original must be subscribed and enabled above this mod,
and the port reads the original's model, skeleton and sound files from its Workshop folder while the game runs.
It is not made or endorsed by ReinOufer. The original's own texts (item names, descriptions, the races, the
start and the patrol's quiz) are in Chinese; the port shows them in English (1.4) and its own texts are English.

Needs the newest Meitou (built and tested on Meitou 0.33.0).


WHAT IT DOES
------------
The Commonwealth:
- Commonwealth start: Nora gets the signal pistol and 5 flares; each pilot is paired with her T-45, whose
  fusion core starts full.
- The Commonwealth quiz recruits the whole patrol (5 pilots and 5 suits) into a new squad of yours.
- 1.4: everything the original names or says in Chinese is shown in English: its 527 armour pieces and their
  finishes, its guns, ammunition and fusion cores with their descriptions, its races, characters, faction,
  start and the quiz (1,709 strings). Only what a player sees is changed; a text the original's author changes
  later stays as the author wrote it.
- 1.4: the original's items show their pictures in the inventory and the equipment slots (the power armour
  pieces, its other armour and clothing, the guns, the ammunition, the fusion cores and cells): the original
  keeps them in folders the game does not search for item pictures, so they were blank.
- Power armour and the original's other armour get their quality values as the original's armour plugin set
  them (cut, blunt, pierce, stun, athletics, stealth by grade).
- Vanilla clothes worn by the Fallout characters (Nora, the vault dweller race, Piper, Cait, Danse) use the
  original's refitted meshes, so they sit on the body.

Power armour:
- Your power armour needs a pilot. An empty suit stands open and does not move or fight (enemies may still
  attack it). Select a character, right-click the suit and choose "Enter power armour": the pilot walks to the
  suit's back and climbs in as the suit opens and closes on them (8 seconds, the original's own clips).
  "Call <name> in" calls the suit's own pilot. Right-click a driven suit to get out ("Exit power armour",
  4 seconds: the pilot climbs out of its back) or to switch its headlamp. Every pilot is seen climbing: the
  Fallout races (Nora, the vault dwellers, Piper, Cait, Danse) with the original's clips, Kenshi's own races
  (Greenlander, Scorchlander, Shek, Hiver, Skeleton...) with the same climb carried over to their skeleton.
  A suit aboard the Vertibird, or a pilot whose skeleton cannot take the climb, gets in out of sight.
- A driven suit fights with the better of its own and its pilot's skills, skill by skill (melee attack and
  defence, dodge, dexterity, the weapon skills, perception, and the work skills: first aid, robotics,
  engineering, science, labouring, smithing, farming, cooking, field medic): a good pilot makes a good suit,
  a poor one does not make it worse. A suit treats wounds with the first-aid kit in its own inventory, and
  a suit is repaired like a robot (with a robotics kit), as in the original. Its strength and toughness stay the suit's own. Everything the suit learns goes to the
  pilot; the suit's own stats stay as they are.
- Power armour is never staggered by a hit, and its blows cannot be blocked (they can be dodged).
- The pilot is sealed in: no harm from blows, bolts, acid, fire, gas, dust or rain, and nobody fights them.
  Select the pilot or the suit to move it; orders given to the pilot drive the suit.
- A suit runs on a fusion core: the port puts one into its belt slot when a pilot gets in (from the suit's or
  the pilot's inventory). A full core lasts ten game days of walking and fighting. Without a charged core the
  suit only walks and does not fight.
- The pilot comes out when the suit is destroyed, and is pulled out when knocked out.
- A driven suit's steps sound like power armour (the original's own footstep sounds), each as a foot lands
  (1.3.3: before, they came every few paces walked, out of time with the legs).
- A driven suit stands powered up when idle (the original's own clip: the pilot's head turns inside the
  helmet). It is heavy: it walks slower than a person and runs no faster than about 8.5 mph.
- A suit with its gun out holds it as in Fallout 4, with the original's rifle clips: ready, single and
  automatic fire, reload, running with it. (Kenshi's aiming clip in the suits' skeleton is a melee swing: the
  gun stayed on the back and the suit "uppercut" when firing.) A shot or a reload moves only the arms and upper
  body; the hips and legs stay steady (1.3.2: the whole suit no longer jolts and circles with each shot).
- Out of combat a driven suit keeps its gun lowered in its hands (standing: Fallout 4's relaxed rifle idle)
  instead of on its back, as in the original. When a fight ends it lowers the gun with Fallout 4's own
  ready-to-relaxed clip first (1.3.2). A suit switches between its standing and walking holds when its legs
  start or stop walking.
- 1.4: the minigun and the gatling laser have their own heavy-gun clips, as in Fallout 4 and the original:
  held at the hip, fired, reloaded, lowered after a fight, held lowered standing, carried walking and running.
  The original keeps them only inside its T45Pilot-placement.dll; the port reads them from there while the
  game runs (nothing of them is shipped). Without that file, or with "Power armour heavy gun clips" off, the
  heavy guns are held as the rifle is.
- 1.4: the gatling laser's and the minigun's barrels spin up as they fire and run down after the last shot (any
  character carrying one, not only the suits).
- 1.4: the gatling laser fires faster: 6.5 shots a second by default (a slider, 2.5 to 10; the game fires every
  gun 2.5 a second). Its damage, range, 500 shots a core and reload are the original's.
- 1.3.3: walking and running with its gun, a suit plays Fallout 4's own walking and running rifle clips, in
  step with its legs (before, the arms, torso and head held still while the legs walked). Standing ready and
  walking, the whole suit takes the Fallout pose, so its armour no longer turns away from the frame at the
  waist. In the relaxed idle the laser rifle sits a little lower in the hands than when moving. (1.4: the laser
  rifle sits 0.1 lower in the hands in every pose.)
- 1.3.2: every change of hold (aiming, a shot, a reload, lowering the gun, setting off, stopping) blends from
  the pose last drawn, so the suit no longer flashes through Kenshi's own pose between two of them. The gun
  poses follow the game clock: they pause with the game and keep pace at 2x and 3x speed.
- The fusion core shows in the round port on the suit's back while it is in the belt slot (the original's own
  place for it; 1.4: a little higher, 0.05).
- The headlamp sits in the lens of each helmet (the original's place for each of the seven helmets: T-45,
  T-51b, T-60, X-01, X-02, Raider, Hellfire); it glows, throws a faint beam and at night lights the ground
  ahead. A suit without a power armour helmet has no headlamp. 1.4: the X-01's eye lenses light up with its
  lamp, as in Fallout 4 (the helmet's texture cannot be switched, so each lens gets a glow of its own size).
- The pilot inside a suit is never seen, on an upper floor or aboard the Vertibird either.
- The suits stay suits in the new game's character editor: they are left out of it (the editor could only
  show a suit as a person, and confirming made it one).

The Vertibird:
- Right-click the character who carries the signal pistol and a green flare (in the world or their portrait)
  and choose "Fire a green flare (call the Vertibird)", or right-click the flare in their inventory: the flare
  goes up and a Vertibird flies in and lands near it, a little way off. One flare is used.
- Select your people, right-click the Vertibird and choose Board: they walk to its right door and take their
  places. Six sit on jump seats, the first one aboard works the minigun at the left door, and two places are
  for power armour (a suit boards with its pilot inside it; an empty suit cannot).
- Right-click it and choose "Choose a drop-off on the map": the world map opens, left-click the place (Esc:
  none). Then "Fly to the drop-off": it takes off, flies there over the terrain, looks for flat open ground
  near the place, lands and lets everyone out at its door. It leaves 20 seconds later unless someone boards.
  The camera stays with it while your people fly in it. A Vertibird nobody boards leaves after 4 minutes.
- The door gunner fires at your enemies in reach on the left side while the Vertibird is on or near the
  ground (as a turret's gunner: the game's own target choice, else the nearest enemy on that side, the
  Turrets skill, its experience).
- It can be shot down. Enemies with bows, crossbows and guns may shoot at the people aboard, in the air or on
  the ground; on the ground fighters with blades and clubs may attack them too. The people aboard are never
  hurt: every shot and blow meant for them strikes the aircraft's hull instead (2,500 points; your own people
  cannot damage it). It warns you at half and at a quarter of its hull, smokes from its engines, and burns.
  With no hull left it falls where it is and crashes: everyone aboard is thrown out beside the wreck, bruised
  and knocked out for half a minute (suits of power armour are not knocked out). The crash kills nobody and
  cuts nothing off. The wreck burns for a minute and a half and then is gone; fire another flare for a new
  Vertibird. Switch "Vertibird can be shot down" off and nobody aboard can be attacked at all.
- A Vertibird nobody is aboard cannot be attacked (enemies attack people, not the aircraft).
- The original's own sounds: the engines, starting and winding down, the landing, the take-off, the wings and
  the cabin doors.
- It flies nose first: it turns towards where it is going, banks into its turns and dips its nose as it speeds
  up. Suits aboard stand powered up in place.
- A save made in flight goes on flying after the load; one made while it falls goes on falling.
- Left-click the Vertibird for its panel (where it is, its hull, who is aboard, the gunner, the drop-off). The
  aircraft and the drop-off are marked on the world map.

Laser guns:
- The AER9 laser rifle and the gatling laser fire red beams: each shot is a solid beam from the muzzle to
  where the bolt will strike (the one it is aimed at, or the hill, wall or body in its way) for a moment, and
  a red streak follows the bolt to where it strikes, with a flash of red
  light where it leaves the gun and where it hits, sparks at the hit, and the one it hits glows red.
- 1.3.3: ranged fighters (everyone who shoots, not only the suits; turrets keep the game's own aim) no longer shoot through a
  hill or ridge, or into a dead or downed body lying between them and their target: they move for a clear
  shot, as the game already has them do for a wall. The Vertibird's door gun lets go of a target the moment
  it falls.
- The laser guns sound as in the original (its three AER9 shots, read from its NoraLaserFX.dll; the crossbow
  sound of the original's data is left out for them).
- 1.4: a laser kill turns the dead to ash, as in Fallout 4: a bright red flare, the body glowing red-hot, sparks,
  ash and smoke, and in a second and a half it has sunk away, leaving a heap of grey ash. A laser kill is one the
  bolt itself makes or, as Kenshi knocks people out long before it kills them and shooters leave the downed
  alone, a death of laser wounds: someone downed by a laser bolt who bleeds out while still down, with no other
  blow since. Not someone knocked out, starved, or finished by a blade. The body is kept where it lay, with its
  gear: click there (the heap) to loot it. Saved with the game (a load forgets laser wounds not yet fatal).
  "Lasers turn the dead to ash" off: bodies stay as they fall.


SETTINGS (Esc > Settings > Mods > Wasteland Expedition Port)
------------------------------------------------------------
  Wasteland Expedition Port              On / Off for the whole mod. (On)
  Commonwealth start kit                 The Commonwealth start's signal kit and pairs. (On)
  Recruit the whole patrol               The quiz recruits the whole patrol, not one person. (On; read when
                                         the game loads)
  Fallout armour values                  The original's armour quality values. (On)
  Fallout clothing fit                   Refitted clothes on the Fallout characters. (On)
  Power armour piloting                  Suits need a pilot (off: they act on their own, as without this mod).
                                         (On)
  Power armour powered idle              A driven suit stands powered up. (On)
  Power armour heavy pace                A driven suit walks slower than a person and runs no faster than
                                         about 8.5 mph. (On)
  Power armour gun poses                 A suit holds its gun as in Fallout 4. (On)
  Power armour heavy gun clips           The minigun and gatling laser with their own clips (1.4). (On)
  Spinning barrels                       The heavy guns' barrels spin when they fire (1.4). (On)
  Gatling laser fire rate                Shots a second, 2.5 to 10 (1.4). (6.5)
  Lasers turn the dead to ash            (1.4) (On)
  Power armour gun in hands              Out of combat a suit holds its gun lowered, not on its back. (On)
  Fusion cores run down                  Off: cores never run down (a suit still needs one). (On)
  Power armour is not staggered          (On)
  Power armour blows cannot be blocked   (On)
  Vertibird                              The flare, the aircraft and its flights. (On)
  Vertibird door gun                     The first person aboard works the door gun. (On)
  Vertibird can be shot down             Enemies may attack the people aboard; their hits strike the hull.
                                         (On)
  Laser beams                            The laser guns' beams, flashes and glow. (On)
  Ranged fighters need a clear shot      Nobody shoots through hills or into bodies on the ground between
                                         them and their target. For every ranged fighter. (On)
  Sounds                                 The original's Vertibird and power armour sounds. (On)
  Camera follows the Vertibird           While your people fly in it. (On)

  The Vertibird can also be switched off by hand in meitou.user.json (the game closed), under "modSettings":
      "FweMeitou": { "Vertibird": "false" }
  Switched off in flight, it puts its passengers on the ground below it and is gone.


CONSOLE
-------
  fwe status | check | original     What is on, the record check, the original's folder, the laser beams,
                                    the sounds.
  fwe suits                         Every suit of yours: who is in it, its fusion core, its pilot.
  fwe enter [now]                   Every free pilot of a start pair walks to their own suit (now: is in at once).
  fwe exit [now]                    Every pilot gets out.
  fwe lamp on | off                 Every driven suit's headlamp.
  fwe vb [status]                   Where the Vertibird is, its hull, who is aboard, the drop-off.
  fwe vb flare                      The selected character uses a green flare (as the right click does).
  fwe vb call                       Calls a Vertibird to the selected character without a flare (a test aid).
  fwe vb board [now]                The selected characters board (none selected: everyone of yours near it;
                                    now: seated at once).
  fwe vb out                        Everyone aboard gets out (on the ground).
  fwe vb dropoff X Z | here | clear The drop-off at world X Z, at the pointer, or none.
  fwe vb fly | away                 Fly to the drop-off; send it away.
  fwe vb damage N                   The hull takes N damage (a test aid: at 0 it is shot down).


GOOD TO KNOW
------------
- Saved in the save game: the pilot/suit pairs, whether the start kit was given, who is inside which suit,
  the headlamps, the Vertibird (where it is and flies, its hull, its drop-off, who is aboard), the laser-ashed
  (1.4). Without the mod
  the save loads as normal; with a save of an older build of this mod the mod starts its own state fresh
  (pilots who were inside are outside, no Vertibird).
- At load the mod checks 195 records of the original. A part whose records are missing switches itself off and
  says so in the log and in F10. The sounds are read from the original's VBFlight.pcm; if that file ever
  changes size (an update of the original), the sounds switch themselves off rather than play the wrong parts.
- What it does not do (Meitou cannot yet), unlike the original:
  - the pilot's name tag, which shows at the suit's feet;
  - the Fallout dodges and the rifle-butt strike (Meitou does not let a mod change which clip a technique
    plays);
  - the headlamp's lit glass: the original draws the lens with its own shader and projects a light pattern onto
    what the beam hits; here the lens shows a glow spot and the beam is a plain light;
  - the 10mm pistol and the assault rifle are plain Kenshi guns here: the original's own code held them, aimed
    them and drew their effects, and its pistol poses are not in its files, so a pistol is held as a rifle.
- With Power Armor Framework (by dausthekaus) installed, the seven suits' chest pieces open its module grid
  (Inventory > MODULES on the suit): Raider 4 x 4, T-45 4 x 5, T-51b 5 x 5, T-60 5 x 6, X-01 and Hellfire 6 x 6,
  X-02 7 x 6, with power from the chest (3 to 7) and the helmet, arms and legs (1 or 2 each). The port only
  lists the suits for it (powerarmor.json); without the framework the file is not read.
- The Vertibird differs from the original: passengers sit on the game's own chair clip (the original's cabin
  clips come out wrong in Meitou) and there is no pilot drawn in the cockpit.


REQUIREMENTS AND INSTALL
------------------------
The newest Meitou (built and tested on 0.33.0) and "Fallout: Wasteland Expedition" (Workshop 3855662295) enabled
above this mod. Put the FweMeitou folder in Kenshi\mods and enable Wasteland Expedition Port in the Meitou
launcher (code mods go last in the list).
