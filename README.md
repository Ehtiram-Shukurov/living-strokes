# Living Strokes

**Draw a line in the air, show it how to move, and it keeps moving that way.**

Living Strokes is a mixed reality drawing app for Meta Quest 3. You draw a stroke with the controller, then you hold the trigger and perform a movement, and the stroke repeats that movement as a loop. There is no timeline and there are no keyframes.

![Draw a heart, perform a movement, and the heart repeats it](Media/draw_perform_loop.gif)

**[Watch the 1 minute video](Media/living_strokes_showcase.mp4)** (with music)

[How it works](#how-it-works) · [Four styles](#one-movement-four-styles) · [From v1 to now](#from-v1-to-now) · [Under the hood](#under-the-hood) · [Performance](#performance) · [Try it](#try-it) · [Controls](#controls)

## How it works

1. **Draw.** Hold the right trigger and move. Press harder for a thicker line.
2. **Perform.** Hold the trigger again and move your hand the way the stroke should move. A white line shows your path.
3. **Loop.** The stroke starts repeating it. Pick a style and a speed, or record again, and keep it when you like it.

Then draw the next one. Every stroke keeps its own movement, so the drawing slowly fills with things you performed. You can also pick several strokes and perform once for all of them, and the movement travels through them like a wave.

## One movement, four styles

You perform first and choose the style after, so you can try one recording in four ways. These clips all come from the same recording. The grey line is the path of the hand and the teal dot retraces it.

| Rope | Turn | Follow | Jump rope |
|:---:|:---:|:---:|:---:|
| <img src="Media/styles/rope.gif" alt="Rope" width="160"> | <img src="Media/styles/turn.gif" alt="Turn" width="160"> | <img src="Media/styles/follow.gif" alt="Follow" width="160"> | <img src="Media/styles/jump_rope.gif" alt="Jump rope" width="160"> |
| One end stays still and the movement runs down to the free end | The stroke turns around its center as one solid piece | The whole stroke follows the hand with a short lag | Both ends stay still and the middle swings |

## From v1 to now

This started as a weekly drawing assignment, then became my final project for a class, and I kept working on it after the class ended.

| First idea, April 2026 | v1, April to May 2026 | Now, December 2026 |
|:---:|:---:|:---:|
| <img src="Media/evolution/1_first_idea.gif" alt="Ribbons that change color and move up and down" width="240"> | <img src="Media/evolution/2_v1.gif" alt="v1: white ribbon strokes and a cyan recording trail" width="240"> | <img src="Media/evolution/3_now.gif" alt="Now: smooth glowing tubes that follow the recorded movement" width="240"> |
| Strokes change color and move up and down by themselves. It made me ask what happens if the movement comes from the person who drew it | The movement comes from your hand for the first time. But every recording is scaled to the same size, so a small movement and a big one look alike | With Rope, shown here, the stroke keeps the path, size and timing of your movement, and you see your hand's path next to it |

What changed since v1:

| | v1 | Now |
|---|---|---|
| **Strokes** | Flat ribbons | Smooth round tubes, thicker when you press harder |
| **Recording** | Countdown, then a fixed 3 seconds | Hold the trigger as long as you need, up to 8 seconds |
| **Movement** | Every recording scaled to the same size | In Rope, the free end moves as far as your hand did (up to 60 cm) and at the same speed |
| **Styles** | 2, chosen before recording | 4, chosen after recording while you watch them |
| **Speed** | A second recorded gesture | Thumbstick |
| **Editing** | Redo while making a stroke, or delete everything | Pick, group, move, copy, undo, change the motion later |
| **Saving** | None | Save, open and autosave, with all the movements |
| **Help** | Green floating text | A panel with the controls and an 8 step tutorial |

<details>
<summary><b>More pictures of the old versions</b></summary>

| Drawing in v1 | Recording a movement in v1 |
|:---:|:---:|
| ![Drawing an orange ribbon in v1](Media/v1/drawing.png) | ![Recording a movement in v1, with a cyan trail](Media/v1/recording.png) |

The original clip of the first idea: [first_prototype.gif](Media/v1/first_prototype.gif)

</details>

The v1 code is under the [`v1` tag](https://github.com/Ehtiram-Shukurov/living-strokes/tree/v1). It is there to read and compare. It doesn't run as it is, because the paint material and the scene setup were never uploaded. The [class report](FinalReport.pdf) also describes v1.

## Under the hood

- **Strokes** are tubes built along a smoothed line. Every vertex knows how far along the stroke it is.
- **The recording** is the position and rotation of the controller, resampled to 120 evenly timed points. If your hand ends far from where it started, the loop plays forward and back or glides back, depending on the style. If it ends close, the small gap is removed so the loop joins.
- **The motion is computed once** per recording and stored in small textures. A vertex shader reads them every frame, so the mesh is not updated on the CPU while it plays.
- **Rope** delays the movement along the stroke and makes it grow toward the free end. An optional bounce comes from a damped spring that is also computed once.
- **Each loop changes a little** in size and timing, so it doesn't look like a recording on repeat.

Most of the app is in [`Assets/Scripts`](Assets/Scripts):

| File | What it does |
|---|---|
| [`VRDrawing.cs`](Assets/Scripts/VRDrawing.cs) | Drawing, picking, moving, copying, undo |
| [`GestureRecorder.cs`](Assets/Scripts/GestureRecorder.cs) | The steps after a stroke: record, choose a style, keep |
| [`GesturePlayback.cs`](Assets/Scripts/GesturePlayback.cs) | Turns a recording into motion textures, one set per stroke |
| [`LivingStroke_GPU.shader`](Assets/Scripts/LivingStroke_GPU.shader) | Moves, lights and glows the strokes |
| [`FollowThrough.cs`](Assets/Scripts/FollowThrough.cs), [`WaveRipple.cs`](Assets/Scripts/WaveRipple.cs) | Bounce for Rope, lag for Follow and Jump rope |
| [`StrokeMeshBuilder.cs`](Assets/Scripts/StrokeMeshBuilder.cs) | Builds the tubes |
| [`SceneStore.cs`](Assets/Scripts/SceneStore.cs) | Saves and opens drawings |
| [`GuidePanel.cs`](Assets/Scripts/GuidePanel.cs), [`AppGuide.cs`](Assets/Scripts/AppGuide.cs) | Panel, menu and tutorial |
| [`BenchmarkRunner.cs`](Assets/Scripts/BenchmarkRunner.cs) | The frame rate test below |
| [`GestureRecorderSelfTest.cs`](Assets/Scripts/GestureRecorderSelfTest.cs) | Runs the whole workflow with fake buttons and a fake hand, no headset needed |

In the code, Turn is called `Pulse` and Follow is called `Wave`, which are their old names from v1.

## Performance

Average frames per second on a Quest 3 at 72 Hz, with Rope strokes, bounce and glow:

| Moving strokes | Shader (the app) | Same motion on the CPU |
|---:|---:|---:|
| 10 | 72 | 72 |
| 50 | 72 | 72, with uneven frames |
| 100 | 72 | 54 |
| 200 | 53 | 30 |

This is one headset and one 30 second run for each number, with generated movements. The CPU version runs on one thread, so a multithreaded one could do better.

## Try it

You need a Meta Quest 3 with developer mode on, and Unity **6000.3.6f1** with Android Build Support.

1. Clone the repo and open the folder in Unity. The first import takes a while.
   ```
   git clone https://github.com/Ehtiram-Shukurov/living-strokes.git
   ```
2. Open `Assets/Scenes/SampleScene.unity`.
3. In **File > Build Profiles**, switch to Android, connect the headset and press **Build And Run**.
4. On the headset the app is called **3DAnim**, under Unknown Sources. The first time, it offers a short tutorial.

## Controls

Almost everything is on the right controller, and the panel shows what each button does at every step. Click the right thumbstick for the menu.

<details>
<summary><b>All controls</b></summary>

| Right controller | While drawing | With strokes picked | After a stroke |
|---|---|---|---|
| Trigger | Draw (harder = thicker) | Done | Record (hold), then keep |
| Grip | Squeeze on a stroke to pick it, hold and move to drag it | Add or remove a stroke | Keep it still, or record again |
| A | | Animate or change the motion | Same movement as last time, or Rope options |
| B | Undo | Delete | Delete |
| Thumbstick | Color and size | | Style and speed |

- **Groups.** Strokes animated together stay a group. Squeezing one picks all of them, and squeezing one again lets go of just that one.
- **Copies.** Press A while dragging to leave a copy there, with its movement.
- **Undo.** B also brings back moves, copies, deletions and motion changes, and the whole drawing after Delete All.
- **Menu** (right thumbstick click or the left menu button). Moving light, glow and sounds, save, open, clear, tutorial, controls.
- **Left hand.** X saves, Y twice opens the last save, and the thumbstick click hides the panel for pictures. Look at your left palm to switch the room on or off.
- **Measuring.** Hold the left thumbstick click for 2 seconds to save every recorded movement to files. Click both thumbsticks to start the frame rate test.

</details>

## Limits

- I haven't run a user study, so I can't say yet how easy or expressive it is for other people.
- Except in Turn, movements larger than 60 cm are scaled down.
- It records the controller, not your bare hands.
- I have only tested it on a Quest 3.

## Credits

Made by Ezra (Ehtiram) Shukurov. It began as the final project for CSCI 8605, 3D Drawing in Extended Reality, at the University of Minnesota.

It started from [CavePainting Lite](https://github.com/ivlab/CavePainting-Lite-Standalone) by the IV/LAB at the University of Minnesota. The project is built on Unity's Mixed Reality template, and `Assets/MRTemplateAssets` and `Assets/Samples` come from Unity.
