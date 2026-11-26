# Living Strokes
### Gesture-Driven Animation for Mixed Reality Drawing

A VR drawing tool built for Meta Quest 3 where the strokes you draw come alive through your own body movement.

---

## Overview

Most VR drawing tools treat a stroke as final the moment you lift your hand. Living Strokes treats it as a starting point.

After drawing a stroke, you perform a physical gesture with your arm. That movement gets recorded, processed, and embedded into the drawing. From that point on, the stroke animates continuously — looping your gesture forever. Every stroke in the scene holds a different movement from a different moment, all alive at the same time.

![First prototype](Media/first_prototype.gif)

---

## Interaction Flow

Instructions appear on a panel that floats a little to the left of your view, below eye level. It follows your head when you turn away.

1. **Draw** — hold the right trigger and move. Press harder for a thicker line. Strokes are smoothed, round and tapered
2. **Record your movement** — hold the trigger, move your hand the way the stroke should move, let go. Grip keeps it as a still drawing instead, B deletes it, A gives it the same movement as the last saved stroke (strokes farther away play it a little later). A white dot marks the end Rope keeps still. A thin line shows where your controller has been. The stroke stays still while you record (also when you record again), so you only see your own movement
3. **Adjust and save** — the stroke already moves, with follow-through: the free end trails a little and swings past. Flick the thumbstick left or right to move the still end to the other side, up or down for faster or slower, trigger to save, grip to record again. A opens **More** (up/down picks, left/right changes, grip goes back): the style; Lag (the free end trails behind), Swing (it swings past and back), Settle (a still pause so it comes to rest) and Stretch (fast parts get longer and thinner). All four off = plain Rope

Styles:
- **Rope** (default) — like a rope you shake: one end of the stroke stays still and your movement runs down to the free end, which moves as far as your hand did. On a closed loop the join stays still
- **Pulse** — the stroke stays in place and moves as one solid piece. It is held at the point nearest your hand when you started recording: that point follows your hand and the stroke swings and tilts around its own center. Twisting your wrist turns it
- **Wave** — your movement ripples along the stroke, each part a moment after the one before

One loop lasts as long as your recording, and the stroke moves by the real distance your hand moved. A sweep (your hand ends far from where it started) plays forward and back instead of being cut. Each loop drifts slightly in size and timing so it does not look like a recording on repeat.

![Recording a gesture](Media/animated_strokes.png)

---


## Controls

Right controller. The same buttons mean the same thing everywhere.

| Button | Meaning | While drawing | After a stroke |
|---|---|---|---|
| Trigger | Yes, do it | Draw (harder = thicker) | Record (hold), save |
| Grip | Back (while drawing: grab strokes) | Pick strokes (hold and touch); with trigger: move | Keep still, record again |
| Thumbstick left / right | Change | Color | Move the still end |
| Thumbstick up / down | More / less | Brush size | Speed |
| A | More | | Same as last (record screen), More menu |
| B | Delete, undo | Undo | Delete the new stroke |

Strokes have a soft glow (Glow Shell on VRDrawing).

Move and copy: while holding grip, hold the trigger and the picked strokes follow your hand, turning with it; their movement turns with them. Press A while moving to leave a copy there (copies farther away play a little later). B undoes it.

Hold grip and touch one moving stroke to change it later without recording again; grip there records a new movement. B there deletes what you picked. B (while drawing) undoes the last motion change or deletion before it undoes strokes.

Hold grip and touch strokes to select several (they turn lighter), then let go and perform one movement: all of them get it, starting with the ones nearest where your hand began, so it travels through them like a wave. For a group, More also has Paint: sweep through the strokes with the trigger held to set the order they move in, or switch to Amount (stick left/right) and touch strokes to make them follow more or less.

Left hand menu (look at your left palm): passthrough toggle and delete all.
Right thumbstick click: travelling light on or off (parts of a stroke brighten while they play a fast part of your movement).
Left controller X saves the drawing (with all movements). Y twice loads the last save. The drawing is also autosaved when the app is paused or closed, and the next time you start the app that autosave counts as your last save. After Delete All or a load, B brings the previous drawing back.
Left thumbstick click: photo mode, hides the instruction panel and the brush dot for screenshots and videos.

---

## Technical Approach

Strokes are built as round tubes along a smoothed, evenly spaced centerline, tapered at the ends, with width from trigger pressure. The gesture recording pipeline samples the right hand position and rotation, resamples it to evenly spaced points in time, strips out straight-line drift from the recorded path and normalizes the remaining deviation — leaving only the character of the movement. That shape gets baked into a one dimensional GPU motion texture at runtime. A custom HLSL vertex shader samples that texture every frame and displaces the stroke's mesh vertices, so the mesh is never touched by C# after the gesture is recorded. Rope and Wave delay the movement along the stroke (Rope also keeps one end still and grows the movement toward the free end). Pulse stores a rotation per sample in a second small texture and turns the whole stroke around its center in the shader.

The interaction system is built as a coroutine-based state machine with a confirmation or choice at every step, giving users full control over what gets committed to the scene.

Built on top of the CavePainting Lite codebase from UMN's IV/LAB.

![Drawing a stroke](Media/gesture_recording.png)

---

## Stack

- Unity 6 (6000.3.6f1)
- Meta Quest 3 with MR passthrough
- XR Interaction Toolkit
- Custom HLSL vertex shader
- C# coroutine state machine

---

## Documentation

Full written report including project documentation, creative process, and reflections: [FinalReport.pdf](FinalReport.pdf)

---

*CSCI 8605 — 3D Drawing in Extended Reality, University of Minnesota*
