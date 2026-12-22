using System.Numerics;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;

static void CheckCalls(ModuleDefinition module, string owner, string name, params string[] expected)
{
    var type = module.GetType("Sims3.Gameplay." + owner);
    var body = type.Methods.Single(m => m.Name == name).Body;
    var code = body.Instructions;
    foreach (var i in code)
        if (i.OpCode.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget &&
            (i.Operand is not Instruction target || !code.Contains(target)))
            throw new Exception($"Broken branch in {owner}.{name} at {i.Offset}");
    var calls = code.Where(i => i.OpCode.Code is Code.Call or Code.Callvirt)
        .Select(i => (MethodReference)i.Operand)
        .Select(m => m.DeclaringType.Name + "." + m.Name)
        .Where(expected.Contains);
    if (!calls.SequenceEqual(expected))
        throw new Exception($"Unexpected calls in {owner}.{name}: {string.Join(", ", calls)}");
}

// With a patched DLL, execute only the three emitted bodies, without game type initializers.
static Type ReadKernels(string path)
{
    using var source = ModuleDefinition.ReadModule(path);
    CheckCalls(source, "Utilities.AlarmManager", "Simulate",
        "SimClock.ConvertToTicks", "AlarmManager.CoreBridge_CatchUp", "PriorityQueue.Add",
        "AlarmManager.InvokeYieldingAlarm", "AlarmTimerCallback.Invoke");
    CheckCalls(source, "Actors.SimUpdate", "CalculateSimEnvironmentScore",
        "SimUpdate.CoreBridge_ScoreLimit", "SimUpdate.CalculateObjectEnvironmentScore",
        "SimUpdate.CoreBridge_RetainScores", "World.TreesWithinRadialRange",
        "SimUpdate.CoreBridge_RetainScores", "SimUpdate.CalculateContributingObjectScore",
        "SimUpdate.CalculateObjectEnvironmentScore", "SimUpdate.CalculateContributingObjectScore");
    Console.WriteLine($"PASS serialized branches and call order ({Path.GetFileName(path)})");
    using var target = ModuleDefinition.CreateModule("TestKernels", ModuleKind.Dll);
    var host = new TypeDefinition("Test", "Kernels", Mono.Cecil.TypeAttributes.Public, target.TypeSystem.Object);
    target.Types.Add(host);
    foreach (var (owner, name) in new[] {
        ("Utilities.AlarmManager", "CatchUp"), ("Actors.SimUpdate", "ScoreLimit"), ("Actors.SimUpdate", "RetainScores") })
    {
        var type = source.GetType("Sims3.Gameplay." + owner);
        var method = type.Methods.Single(m => m.Name == "CoreBridge_" + name);
        var body = method.Body;
        method.ReturnType = target.ImportReference(method.ReturnType);
        foreach (var p in method.Parameters) p.ParameterType = target.ImportReference(p.ParameterType);
        foreach (var v in body.Variables) v.VariableType = target.ImportReference(v.VariableType);
        foreach (var i in body.Instructions)
            if (i.Operand is MethodReference call) i.Operand = target.ImportReference(call);
        type.Methods.Remove(method);
        host.Methods.Add(method);
    }
    using var stream = new MemoryStream();
    target.Write(stream);
    return Assembly.Load(stream.ToArray()).GetType("Test.Kernels", true)!;
}

if (args is ["--fastload", var loadDir])
{
    FastLoadTests.Run(loadDir);
    return;
}
CasEquivalence.Run();
GridEquivalence.Run();
RowReuseTests.Run();
if (args is ["--grid", var uiImage])
{
    EmittedGridTests.Run(uiImage);
    EmittedRowTests.Run(uiImage);
    return;
}
var kernels = args.Length == 0 ? null : ReadKernels(args.Single());
T Bind<T>(string owner, string name) where T : Delegate
{
    var type = kernels ?? Assembly.LoadFrom(Path.GetFullPath(
        "../../../../../src/CoreBridge.Patcher/bin/Release/net8.0/CoreBridge.Patcher.dll",
        AppContext.BaseDirectory)).GetType("CoreBridge.Patcher.Patches." + owner, true)!;
    return type.GetMethod(kernels == null ? name : "CoreBridge_" + name,
        BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<T>();
}

var catchUp = Bind<Func<long, long, long, long>>("AlarmPatches", "CatchUp");
var limit = Bind<Func<int, float, float, int>>("EnvironmentScorePatches", "ScoreLimit");
var retain = Bind<Action<List<float>, int, int, float, uint>>("EnvironmentScorePatches", "RetainScores");
var random = new Random(73191);

void CheckAlarm(long due, long now, long period)
{
    long expected = due;
    BigInteger gap = (BigInteger)now - due;
    if (gap > 0 && gap <= long.MaxValue && period > 0)
    {
        // Bound the literal loop for extreme dates. The remainder oracle also detects overflow.
        BigInteger advance = gap + (period - gap % period) % period;
        if (advance <= long.MaxValue && due + advance <= long.MaxValue)
        {
            if (gap / period < 10000)
                while (expected < now) expected = checked(expected + period);
            else
                expected = (long)(due + advance);
        }
    }
    long actual = catchUp(due, now, period);
    if (expected != actual)
        throw new Exception($"Alarm ({due}, {now}, {period}): expected {expected}, got {actual}");
}

long[] edges = [long.MinValue, long.MinValue + 1, -10, -1, 0, 1, 2, 10, long.MaxValue - 1, long.MaxValue];
foreach (long d in edges)
foreach (long n in edges)
foreach (long p in edges)
    CheckAlarm(d, n, p);
for (int i = 0; i < 150000; i++)
{
    long due = random.NextInt64(-1000000000000, 1000000000000);
    long period = i % 10 == 0 ? 1 : random.Next(1, 1000);
    long delay = (i % 7) switch { 0 => 1, 1 => period * random.Next(1, 60), _ => random.Next(1, 2048) };
    CheckAlarm(due, due + delay, period);
}
Console.WriteLine("PASS alarmCatchUp (151000 cases)");

static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

static int Score(List<float> sorted, float positive, float factor, int k)
{
    uint rank = 0;
    foreach (float value in sorted)
    {
        float weight = Math.Max(-factor * rank / k + factor, 0f);
        if (weight == 0f) break;
        positive += value * weight;
        rank++;
    }
    return Bits(Math.Clamp(positive, 0f, 100f));
}

foreach (float invalid in new[] { -1f, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
    if (limit(5, invalid, 1) != 0 || limit(5, 0, invalid) != 0)
        throw new Exception("Non-stock result for unsupported tuning");
if (limit(0, 0, 1) != 0 || limit(-1, 0, 1) != 0 || limit(5, 1, 1) != 0 || limit(5, 0, 0) != 0)
    throw new Exception("Invalid count, floor or coefficient accepted");

var full = new List<float>();
var bounded = new List<float>();
int fallback = 0;
for (int k = 1; k <= 15; k++)
{
    if (limit(k, 0, 1) != k) throw new Exception($"Unexpected fallback for K={k}");
    bounded.Clear();
    retain(bounded, k, -1, 2f, uint.MaxValue);
    if (bounded.Count != k || bounded.Any(v => v != 2f)) throw new Exception("Tree cap failed");
    for (int trial = 0; trial < 3000; trial++)
    {
        float factor = trial % 2 == 0 ? 1f : random.NextSingle();
        int cap = limit(k, 0, factor);
        if (cap == 0) fallback++;
        full.Clear();
        bounded.Clear();
        int objects = random.Next(0, 50);
        int trees = random.Next(0, 9);
        for (int i = 0; i < objects + trees; i++)
        {
            float value = i % 3 == 0 ? random.NextSingle() * 9 : random.Next(-4, 6);
            uint copies = i < objects ? 1u : (uint)random.Next(0, 48);
            if (value > 0)
                for (int j = 0; j < copies; j++) full.Add(value);
            if (i < objects)
            {
                int before = bounded.Count;
                if (value > 0) bounded.Add(value);
                retain(bounded, cap, before, 0, 1);
            }
            else if (value > 0)
            {
                if (cap > 0) retain(bounded, cap, -1, value, copies);
                else for (int j = 0; j < copies; j++) bounded.Add(value);
            }
            if (cap > 0 && bounded.Count > cap) throw new Exception("Score cap exceeded");
        }

        full.Sort();
        full.Reverse();
        bounded.Sort();
        bounded.Reverse();
        float seed = random.NextSingle() * 10 + (trial % 10 == 0 ? 90f : 0f);
        if (bounded.Count != (cap == 0 ? full.Count : Math.Min(cap, full.Count)) ||
            !bounded.Select(Bits).SequenceEqual(full.Take(bounded.Count).Select(Bits)) ||
            Score(full, seed, factor, k) != Score(bounded, seed, factor, k))
            throw new Exception($"Score mismatch at K={k}, trial={trial}, coefficient={factor:R}");
    }
}
Console.WriteLine($"PASS boundedEnvironmentScores (45000 cases, {fallback} stock fallbacks)");
