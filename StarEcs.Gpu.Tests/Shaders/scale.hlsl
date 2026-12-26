// Writes each number times a factor plus an amount.
struct Values { uint count; int factor; int amount; };
[[vk::push_constant]] Values values;
[[vk::binding(0)]] StructuredBuffer<int> numbers;
[[vk::binding(1)]] RWStructuredBuffer<int> results;

[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x < values.count) results[id.x] = numbers[id.x] * values.factor + values.amount;
}
