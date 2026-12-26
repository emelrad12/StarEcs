# Accelerator

The accelerator is the graphics card, open to everything in the program. It runs compute shaders and traces rays with the card's ray tracing hardware. StarEcs opens it with the program, as it starts the scheduler, so all users share one device. It is optional: no part of StarEcs needs a card. Physics casts [big batches of rays](physics.md#ray-casts-and-range-queries) on it.

It lives in an assembly of its own, `StarEcs.Gpu`, and uses Vulkan. Its types are the building blocks below and nothing more: it does not run queries and does not know components.

## Starting

```csharp
Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Ship).Assembly], UseAccelerator = true });
Accelerator? card = Ecs.Accelerator;
```

`EcsSettings.UseAccelerator` switches it on; it is off by default. `Ecs.Initialize` then takes a card with:

- Vulkan 1.2 and the extensions `VK_KHR_ray_query`, `VK_KHR_acceleration_structure` and `VK_KHR_push_descriptor`;
- the scalar block layout, so that shaders read structs as C# lays them out.

NVIDIA's cards since the RTX 20 series and AMD's since the RX 6000 series have all of that. Of several cards it takes a separate one before one built into the processor, and then the one with the most memory.

`Ecs.Accelerator` is null when it is not switched on, and when the machine has no such card or no Vulkan at all. Having no card is normal, so nothing is thrown, and every user of the accelerator needs another way to do its work. A card that fails later throws `InvalidOperationException`, which ends the program like any other error.

Together with the single-threaded scheduler mode it throws. That mode gives the same results on every run, and a card does not promise that.

`Ecs.Dispose` waits for the card, frees everything that was made with it, and closes it. Whoever kept the accelerator gets an `ObjectDisposedException` from then on. Anything can also be disposed earlier, once no work that uses it has steps left to do.

## Building blocks

| Type | What it is |
|---|---|
| `GpuBuffer<T>` | An array of unmanaged values. `Upload` memory is written by the processor through `Span`, `Download` memory is read by it, and `Card` memory is the fastest for shaders. |
| `ComputeShader` | A compiled shader (SPIR-V) and what it binds: buffers and ray scenes, in the order of their binding numbers. |
| `BoxModel` | Boxes that rays can meet, built once. The shader decides what is hit inside each box, so any shape can be described. |
| `RayScene` | Many placed `BoxModel`s, which rays search. It is built on the card from a buffer of `RayInstance`s, and anew whenever one of them moves. |
| `GpuWork` | A list of steps: `Copy`, `Run` and `Build`. `Start` sends it and `Wait` blocks until it is done. |

This runs a shader that turns a thousand numbers into a thousand results, 64 for each group. `Double.spv` is any compute shader with two buffers and one integer value:

```csharp
int[] input = [.. Enumerable.Range(0, 1000)];
byte[] spirv = File.ReadAllBytes("Double.spv");

GpuBuffer<int> numbers = card.CreateBuffer<int>(1000, GpuMemory.Upload);
GpuBuffer<int> results = card.CreateBuffer<int>(1000, GpuMemory.Card);
GpuBuffer<int> answer = card.CreateBuffer<int>(1000, GpuMemory.Download);
ComputeShader shader = card.CreateShader(spirv, GpuBinding.Buffer, GpuBinding.Buffer);

input.CopyTo(numbers.Span);
using GpuWork work = card.CreateWork();
work.Run(shader, groups: 16, values: 1000, numbers, results);
work.Copy(results, answer, 1000);
work.Start();
work.Wait();                              // answer.Span now holds the results
```

- **Order.** Each step sees what all steps before it wrote, and what work that was started earlier wrote. Nobody has to state what depends on what. The price is that steps never overlap, so put things that can run at once into one shader run.
- **Threads.** Any thread may use the accelerator, and several may run work at once. One `GpuWork` belongs to one thread at a time.
- **Waiting.** `Wait` puts the calling thread to sleep until the card is done, and it runs no queued work meanwhile, unlike a thread that waits for a job. This is safe on a worker as well: the card needs no worker to finish, so nothing can wait for itself.
- **Limits.** A `Run` takes up to 65,535 groups and up to 128 bytes of values, and a shader binds up to 32 resources, which every card can do. A scene must have been built before a shader searches it.
- **Use again.** After `Wait` a `GpuWork` is empty and can be filled again. Filling, starting and waiting allocate no managed memory.

## Shaders

A shader is a compute shader for Vulkan 1.2 with the entry point `main`. Its resources are in descriptor set 0 with binding numbers from 0 up without gaps, and `values` are its push constants. It may use what every card with the features above has; other optional features, such as 64-bit numbers, are not switched on.

HLSL needs `-fvk-use-dx-layout` to lay structs out as C# does. Without it, a `float3` in a buffer takes 16 bytes instead of 12 and everything after it is read from the wrong place.

A project with HLSL shaders imports `Shaders.targets` and lists them as `HlslShader` items. They are compiled with the right options when the project is built, and lie in the assembly as `<name>.spv`. The compiler comes as a package and is a Windows program, so such a project is built on Windows. Nothing of it is needed to run.

## Speed

- **Moving data costs more than tracing.** Of the 1.9 ms that 285,000 rays from the processor and their hits take on a laptop RTX 5070 Ti, 0.12 ms are tracing. Work that makes its rays and reads its hits on the card avoids most of the rest.
- **A card with little to do falls asleep.** With one short batch every 100 ms and no picture to draw, an NVIDIA card drops to its slowest state within about ten seconds, and the same batch takes 11 ms.
- **Work goes to the queue that only computes,** where the card has one, so it runs beside another program's picture.

## Code map

- `StarEcs.Gpu/Accelerator.cs`: makes everything, and keeps what has to be freed.
- `StarEcs.Gpu/VulkanCard.cs`, `CardChoice.cs`: opening the device, and which card is taken.
- `StarEcs.Gpu/GpuWork.cs`: the list of steps and the waiting between them.
- `StarEcs.Gpu/GpuBuffer.cs`, `ComputeShader.cs`, `RayScene.cs`: the building blocks. `CardMemory.cs` and `RayStructure.cs` are what buffers, models and scenes are made of.
- `Shaders.targets`: compiles a project's shaders.

## Testing

`StarEcs.Gpu.Tests` uses shaders of its own, through public members. On a machine without a usable card the tests that need one are inconclusive.

Vulkan does not report misuse by itself. To check a change, run the tests as a program under the validation layer of the Vulkan SDK (`VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation`, `VK_LAYER_VALIDATE_SYNC=1`). The usual test host hides what the layer prints; a build with `EnableMSTestRunner` and the output type `Exe` shows it.
