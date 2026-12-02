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
3. **Keep it** — the stroke already moves. All styles are shown side by side: thumbstick left or right picks one, up or down changes the speed, trigger keeps it, grip records again. With Rope, A opens its options: Bounce (off, soft, medium, strong) and which end stays still

Styles:
- **Rope** (default) — like a rope you shake: one end of the stroke stays still and your movement runs down to the free end, which moves as far as your hand did. On a closed loop the join stays still
- **Turn** — the stroke stays in place and moves as one solid piece. It is held at the point nearest your hand when you started recording: that point follows your hand and the stroke swings and tilts around its own center. Twisting your wrist turns it
- **Follow** — the whole stroke does what your hand did, at about three quarters of its size, with a short lag running along it
- **Jump rope** — both ends stay still and your movement swings the middle

While you choose a style, a thin line shows the path your hand took and a teal dot retraces it in step with the stroke.

One loop lasts as long as your recording, and the stroke moves by the real distance your hand moved. A sweep (your hand ends far from where it started) plays forward and back instead of being cut. Each loop drifts slightly in size and timing so it does not look like a recording on repeat.

![Recording a gesture](Media/animated_strokes.png)

---


## Controls

The first time, a welcome card offers an 8 step tutorial. Right stick click shows the controls again.

| Button (right) | While drawing | Strokes picked | After a stroke |
|---|---|---|---|
| Trigger | Draw (harder = thicker) | Done | Record (hold), keep |
| Grip on a stroke | Squeeze: pick. Hold and move: drag | Add or remove | Keep still, record again |
| A | | Animate / change motion | Same as last, Rope options |
| B | Undo | Delete | Delete |
| Thumbstick | Color, size | | Style, speed |

**Picking and groups.** The stroke you would grab lights up. Squeeze strokes to pick them, then press A and perform once: all of them get the movement, starting with the ones nearest where your hand began, so it travels through them like a wave. Strokes animated together stay a group: squeezing one picks all of it, and squeezing one again lets go of just that one.

**Moving and copying.** Hold grip on a stroke and move to drag it (or everything picked, or its whole group). It turns with your hand and its movement turns with it. Press A while dragging to leave a copy there; copies farther away play a little later.

B undoes the last move, copy, deletion or motion change before it undoes strokes. After Delete All or a load, B brings the previous drawing back.

Left hand menu (look at your left palm): passthrough toggle and delete all.
Right thumbstick click (or the left menu button): the menu, with moving light, glow and sounds on or off, save, open, clear, tutorial and controls. While moving, parts of a stroke brighten when they play a fast part of your movement.
Measuring: hold the left thumbstick click for 2 seconds to save every recorded movement to files; both stick clicks start the frame time benchmark.
Left controller X saves the drawing (with all movements). Y twice loads the last save. The drawing is also autosaved when the app is paused or closed, and the next time you start the app that autosave counts as your last save.
Left thumbstick click: photo mode, hides the instruction panel and the brush dot for screenshots and videos.

---

## Technical Approach

Strokes are built as round tubes along a smoothed, evenly spaced centerline, tapered at the ends, with width from trigger pressure. The gesture recording pipeline samples the right hand position and rotation, resamples it to evenly spaced points in time, strips out straight-line drift from the recorded path and normalizes the remaining deviation — leaving only the character of the movement. That shape gets baked into a one dimensional GPU motion texture at runtime. A custom HLSL vertex shader samples that texture every frame and displaces the stroke's mesh vertices, so the mesh is never touched by C# after the gesture is recorded. Rope delays the movement along the stroke, keeps one end still and grows the movement toward the free end. Follow and Jump rope scale the movement to the stroke, delay it by up to 0.3 s along it and bake one loop into a texture. Turn stores a rotation per sample in a second small texture and turns the whole stroke around its center in the shader.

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
