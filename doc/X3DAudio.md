# X3DAudio spatial audio (Preview 5 candidate)

The Windows x64 X3DAudio 1.7 calculation ABI is provided by the Windows XAudio2.9 runtime (`xaudio2_9.dll`), not the legacy DirectX redistributable. The SDK exposes raw packed listener, emitter, curves, cones, DSP settings and handle types in `Windows.Win32.Media.Audio.X3DAudio`, and a narrow managed mono-source calculator in `DXSharp.Audio`.

Construct `SpatialAudioMixer` with the mastering voice's output speaker mask and the speed of sound expressed in the game's world units. Each update supplies listener and emitter poses (left-handed coordinates; unit orthogonal front/up vectors) and a reusable destination matrix. `CalculateMono` returns doppler, distance, LPF and reverb coefficients, without owning audio voices.

```csharp
using System.Numerics;
using DXSharp.Audio;

var mixer = new SpatialAudioMixer(3); // Stereo fixture; use the actual mastering voice mask in a game.
var listener = new SpatialAudioPose(Vector3.Zero, Vector3.Zero, Vector3.UnitZ, Vector3.UnitY);
var emitter = listener with { Position = new Vector3(5,0,8) };
float[] matrix = new float[mixer.ChannelCount];
SpatialAudioResult dsp = mixer.CalculateMono(listener,emitter,matrix);
```

Apply the matrix and frequency ratio to the source voice through XAudio2. Caller remains responsible for audio graph lifetime, effect routing, scaling/limiting and source channel configuration. The wrapper is deliberately mono; callers can use the native declarations for custom source layouts, cones, or distance curves. The raw declarations require valid native pointers and channel sizes.

Tests compare x64 sizes and selected offsets to a C++ fixture compiled against Windows SDK headers, call the runtime for stereo panning/doppler, and verify invalid managed pose and matrix inputs. Actual playback on a hardware device, multichannel emitter convenience, streaming voices, and device changes require further qualification.
