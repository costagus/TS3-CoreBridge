using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static Mono.Cecil.Cil.Instruction;
using static Mono.Cecil.Cil.OpCodes;

namespace CoreBridge.Patcher.Patches;

internal static partial class FastLoadPatches
{
    static string Slot(bool pinned) => pinned ? "FastLoadStaticV1" : "FastLoadLazyV1";

    // UI may be stock even when Gameplay was patched. Discover the matching slot once
    // at startup so a missing UI patch cannot strand an empty catalog.
    static void Defer(MethodDefinition parse, bool pinned)
    {
        var module = parse.Module;
        var types = module.TypeSystem;
        var store = parse.Body.Instructions.Single(i => i.OpCode == Stsfld &&
            i.Operand is FieldReference { Name: "sInteractiveLoadScreens" });
        var screens = (FieldReference)store.Operand;
        var listCtor = (MethodReference)store.Previous.Operand;
        var function = new TypeReference("Sims3.UI", "Function", module, screens.DeclaringType.Scope);
        var ctor = new MethodReference(".ctor", types.Void, function) { HasThis = true };
        ctor.Parameters.Add(new(types.Object));
        ctor.Parameters.Add(new(types.IntPtr));

        TypeReference SystemType(string ns, string name, bool value = false) =>
            new(ns, name, module, types.CoreLibrary, value);
        var type = SystemType("System", "Type");
        var info = SystemType("System.Reflection", "FieldInfo");
        var fromHandle = new MethodReference("GetTypeFromHandle", type, type);
        fromHandle.Parameters.Add(new(SystemType("System", "RuntimeTypeHandle", true)));
        var getField = new MethodReference("GetField", info, type) { HasThis = true };
        getField.Parameters.Add(new(types.String));
        var set = new MethodReference("SetValue", types.Void, info) { HasThis = true };
        set.Parameters.Add(new(types.Object));
        set.Parameters.Add(new(types.Object));

        // Publish only a complete catalog. Reentrant requests must never index a partial sheet.
        var pending = new VariableDefinition(screens.FieldType);
        parse.Body.Variables.Add(pending);
        foreach (var i in parse.Body.Instructions.Where(i => i.Operand == screens ||
                     i.Operand is FieldReference f && f.FullName == screens.FullName))
        {
            i.OpCode = i == store ? Stloc : Ldloc;
            i.Operand = pending;
        }
        var publish = parse.Body.Instructions.Last();
        publish.OpCode = Ldloc;
        publish.Operand = pending;
        var body = parse.Body.GetILProcessor();
        var finish = Create(Ret);
        body.Emit(Brfalse, finish);
        body.Emit(Ldloc, pending);
        body.Emit(Stsfld, screens);
        body.Append(finish);
        parse.Body.SimplifyMacros();
        parse.Body.OptimizeMacros();

        var wrapper = new MethodDefinition(Parse, parse.Attributes, types.Void);
        parse.Name = "CoreBridge_ReadInteractiveData";
        parse.IsPrivate = true;
        parse.DeclaringType.Methods.Add(wrapper);
        wrapper.Body.InitLocals = true;
        var slot = new VariableDefinition(info);
        wrapper.Body.Variables.Add(slot);
        var il = wrapper.Body.GetILProcessor();
        var stock = Create(Call, parse);
        var done = Create(Ret);
        var begin = Create(Ldtoken, screens.DeclaringType);
        il.Append(begin);
        il.Emit(Call, fromHandle);
        il.Emit(Ldstr, "CoreBridge_" + Slot(pinned));
        il.Emit(Callvirt, getField);
        il.Emit(Stloc, slot);
        il.Emit(Ldloc, slot);
        var fallback = Create(Leave, stock);
        il.Emit(Brfalse, fallback);
        if (!pinned)
        {
            var config = new TypeReference("Sims3.SimIFace", "DeviceConfig", module,
                module.AssemblyReferences.Single(a => a.Name == "SimIFace"));
            var get = new MethodReference("GetOption", types.Boolean, config);
            get.Parameters.Add(new(types.String));
            get.Parameters.Add(new(new ByReferenceType(types.UInt32)));
            var option = new VariableDefinition(types.UInt32);
            wrapper.Body.Variables.Add(option);
            il.Emit(Ldstr, "EnableInteractiveLoading");
            il.Emit(Ldloca, option);
            il.Emit(Call, get);
            il.Emit(Brfalse, fallback);
            il.Emit(Ldloc, option);
            il.Emit(Brtrue, fallback);
        }
        il.Emit(Ldloc, slot);
        il.Emit(Ldnull);
        il.Emit(Ldnull);
        il.Emit(Ldftn, parse);
        il.Emit(Newobj, ctor);
        il.Emit(Callvirt, set);
        il.Emit(Newobj, listCtor);
        il.Emit(Stsfld, screens);
        il.Emit(Leave, done);
        il.Append(fallback);
        var denied = Create(Pop);
        il.Append(denied);
        il.Emit(Leave, stock);
        il.Append(stock);
        il.Append(done);
        wrapper.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
        {
            CatchType = SystemType("System", "Exception"), TryStart = begin, TryEnd = denied,
            HandlerStart = denied, HandlerEnd = stock
        });
    }

    static void InstallLoader(MethodDefinition choose, MethodDefinition next, bool pinned)
    {
        var owner = choose.DeclaringType;
        var function = owner.Module.GetType("Sims3.UI.Function");
        var slot = PatchHelpers.Transient(owner, Slot(pinned), function, FieldAttributes.Public | FieldAttributes.Static);
        var screens = Field(owner, "sInteractiveLoadScreens");
        var count = (MethodReference)choose.Body.Instructions.Single(i => i.Offset == 0x77).Operand;
        var ensure = new MethodDefinition("CoreBridge_EnsureInteractiveData",
            MethodAttributes.Private | MethodAttributes.Static, owner.Module.TypeSystem.Boolean);
        owner.Methods.Add(ensure);
        var il = ensure.Body.GetILProcessor();
        var empty = Create(Ldc_I4_0);
        var check = Create(Ldsfld, screens);
        il.Emit(Ldsfld, screens);
        il.Emit(Brfalse, empty);
        il.Emit(Ldsfld, screens);
        il.Emit(Callvirt, count);
        il.Emit(Brtrue, check);
        il.Emit(Ldsfld, slot);
        il.Emit(Brfalse, empty);
        // Consume the callback before invoking it. Recursive requests see an empty list.
        il.Emit(Ldsfld, slot);
        il.Emit(Ldnull);
        il.Emit(Stsfld, slot);
        il.Emit(Callvirt, function.Methods.Single(m => m.Name == "Invoke"));
        il.Append(check);
        il.Emit(Brfalse, empty);
        il.Emit(Ldsfld, screens);
        il.Emit(Callvirt, count);
        il.Emit(Ldc_I4_0);
        il.Emit(Cgt);
        il.Emit(Ret);
        il.Append(empty);
        il.Emit(Ret);

        var read = choose.Body.Instructions.Single(i => i.Offset == 0x0d);
        Before(choose, read, Create(Ldloc_0), Create(Brfalse, read),
            Create(Call, ensure), Create(Brtrue, read), Create(Ldc_I4_0), Create(Stloc_0));
        if (!pinned)
        {
            // The stock no-repeat loop skips its first draw on a one-item catalog.
            var ready = choose.Body.Instructions.Single(i => i.Offset == 0x42);
            var disabled = choose.Body.Instructions.Single(i => i.Offset == 0xfe);
            Before(choose, ready, Create(Ldsfld, screens), Create(Callvirt, count), Create(Ldc_I4_1),
                Create(Bne_Un, ready), Create(Ldsfld, Field(owner, "sFirstTimeTravelingToFuture")),
                Create(Brtrue, disabled), Create(Ldc_I4_0), Create(Stsfld, Field(owner, "sChosenLoadScreen")));
            var entry = next.Body.Instructions[0];
            Before(next, entry, Create(Call, ensure), Create(Brtrue, entry), Create(Ldc_I4_0), Create(Ret));
        }
    }
}
