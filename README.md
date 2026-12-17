# Strike Night 🎳

A neon 3D bowling game made in **Unity 6 (URP)**: lathe-turned regulation pins, physics-driven strikes, slow-motion cinematic impact cameras, synthesized sound, and **online multiplayer for 1–4 players anywhere in the world**.

### ▶ Play in your browser: **https://ayan-9.github.io/strike-night-bowling/**

## How to play

| Key | Action |
| --- | --- |
| **A / D** | Move the ball left / right |
| **Q / E** | Aim angle |
| **Z / X** | Spin (curves the ball left / right in the back half of the lane) |
| **Space** | Hold to charge power, release to throw |
| **C** | Cycle cameras |
| **R** | Restart (local games) |
| **Esc** | Back to menu / leave online room |

**Tip:** start the ball off-centre and spin it back towards the 1-3 (or 1-2) pocket for strikes.

## Multiplayer

- **Same screen:** pick 1–4 players and take turns.
- **Online:** one player clicks **HOST GAME** and shares the 6-character code; friends type it and click **JOIN GAME**. The host starts the match.
  Online play uses Unity Relay over secure WebSockets, so browser and desktop players can share a room with no port forwarding.

## Features

- Cinemachine 3: orbital follow + hard look-at cameras, a **state-driven camera** driven by an Animator, impulse camera shake
- Ball chase cam → slow-motion orbiting impact shot → pin orbit
- Procedural art: lathe pin mesh, swirled resin balls, maple lane boards, neon lighting, realtime reflections, bloom/ACES post-processing
- Procedurally synthesized audio (roll, pin clacks, crash, crowd, fanfare)
- 10-pin scoring with strikes, spares and 10th-frame bonus balls; DOUBLE / TURKEY callouts
- Netcode for GameObjects + Unity Relay; thrower-authoritative physics with snapshot streaming
- Hidden bowler rig showing inverse kinematics and an avatar-masked animation layer

## Building it yourself

1. Open the project in **Unity 6000.3** (URP).
2. Open `Assets/Scenes/BowlingSandbox.unity` and press Play.
3. Builds: **Tools → Bowling → Build WebGL (GitHub Pages)** or **Build Windows Player**.

Online play needs the project linked to a Unity Cloud project with Relay enabled (Edit → Project Settings → Services).
