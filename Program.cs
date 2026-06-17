using dnlib.DotNet;
using dnlib.DotNet.Emit;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage:");
    Console.Error.WriteLine("  dotnet run -- <UnityEditor.CoreModule.dll input> <UnityScaleFix.Helpers.dll> <output dll>");
    Environment.ExitCode = 2;
    return;
}

var inputPath = Path.GetFullPath(args[0]);
var helperPath = Path.GetFullPath(args[1]);
var outputPath = Path.GetFullPath(args[2]);

Console.WriteLine($"Input:  {inputPath}");
Console.WriteLine($"Helper: {helperPath}");
Console.WriteLine($"Output: {outputPath}");

if (!File.Exists(inputPath))
    throw new FileNotFoundException("Input DLL not found", inputPath);

if (!File.Exists(helperPath))
    throw new FileNotFoundException("Helper DLL not found", helperPath);

var resolver = new ModuleContext();
var asmResolver = new AssemblyResolver();
resolver.AssemblyResolver = asmResolver;

// Let dnlib resolve Unity dependencies from the input directory.
asmResolver.AddToCache(ModuleDefMD.Load(inputPath));

var targetModule = ModuleDefMD.Load(inputPath, resolver);
var helperModule = ModuleDefMD.Load(helperPath);

var mainView = targetModule.Find("UnityEditor.MainView", isReflectionName: false)
    ?? throw new Exception("Type not found: UnityEditor.MainView");

var setPosition = mainView.Methods.FirstOrDefault(m =>
    m.Name == "SetPosition" &&
    m.MethodSig.Params.Count == 1 &&
    m.MethodSig.Params[0].FullName == "UnityEngine.Rect")
    ?? throw new Exception("Method not found: UnityEditor.MainView.SetPosition(UnityEngine.Rect)");

if (!setPosition.HasBody)
    throw new Exception("MainView.SetPosition has no body.");

var helperType = helperModule.Find("UnityScaleFix.MainViewFix", isReflectionName: false)
    ?? throw new Exception("Helper type not found: UnityScaleFix.MainViewFix");

var helperMethod = helperType.Methods.FirstOrDefault(m =>
    m.Name == "AfterSetPosition" &&
    m.MethodSig.Params.Count == 1)
    ?? throw new Exception("Helper method not found: MainViewFix.AfterSetPosition(object)");

// Avoid injecting duplicate type on repeated runs against already-patched input.
if (targetModule.Find("UnityScaleFix.MainViewFix", isReflectionName: false) != null)
    throw new Exception("Target already contains UnityScaleFix.MainViewFix. Restore clean backup first.");

// Import the helper type into target module.
var importer = new Importer(targetModule);

var injectedType = new TypeDefUser(
    helperType.Namespace,
    helperType.Name,
    importer.Import(helperType.BaseType)
)
{
    Attributes = helperType.Attributes
};

targetModule.Types.Add(injectedType);

// Copy fields if any.
foreach (var field in helperType.Fields)
{
    var newField = new FieldDefUser(
        field.Name,
        importer.Import(field.FieldSig),
        field.Attributes
    );

    injectedType.Fields.Add(newField);
}

// Copy methods.
var methodMap = new Dictionary<MethodDef, MethodDef>();

foreach (var method in helperType.Methods)
{
    var newMethod = new MethodDefUser(
        method.Name,
        importer.Import(method.MethodSig),
        method.ImplAttributes,
        method.Attributes
    );

    injectedType.Methods.Add(newMethod);
    methodMap[method] = newMethod;
}

// Copy method bodies.
foreach (var method in helperType.Methods)
{
    if (!method.HasBody)
        continue;

    var newMethod = methodMap[method];
    newMethod.Body = new CilBody
    {
        InitLocals = method.Body.InitLocals,
        MaxStack = method.Body.MaxStack
    };

    var bodyImporter = new Importer(targetModule);

    var instrMap = new Dictionary<Instruction, Instruction>();

    foreach (var instr in method.Body.Instructions)
    {
        object? operand = instr.Operand;

        if (operand is IType typeOperand)
            operand = bodyImporter.Import(typeOperand);
        else if (operand is IMethod methodOperand)
            operand = bodyImporter.Import(methodOperand);
        else if (operand is IField fieldOperand)
            operand = bodyImporter.Import(fieldOperand);
        else if (operand is MethodDef md && methodMap.TryGetValue(md, out var mappedMethod))
            operand = mappedMethod;

        var cloned = new Instruction(instr.OpCode, operand);
        instrMap[instr] = cloned;
        newMethod.Body.Instructions.Add(cloned);
    }

    foreach (var eh in method.Body.ExceptionHandlers)
    {
        newMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(eh.HandlerType)
        {
            CatchType = eh.CatchType == null ? null : bodyImporter.Import(eh.CatchType),
            TryStart = eh.TryStart == null ? null : instrMap[eh.TryStart],
            TryEnd = eh.TryEnd == null ? null : instrMap[eh.TryEnd],
            HandlerStart = eh.HandlerStart == null ? null : instrMap[eh.HandlerStart],
            HandlerEnd = eh.HandlerEnd == null ? null : instrMap[eh.HandlerEnd],
            FilterStart = eh.FilterStart == null ? null : instrMap[eh.FilterStart],
        });
    }

    foreach (var instr in newMethod.Body.Instructions)
    {
        if (instr.Operand is Instruction target && instrMap.TryGetValue(target, out var mapped))
            instr.Operand = mapped;
        else if (instr.Operand is IList<Instruction> targets)
            instr.Operand = targets.Select(t => instrMap[t]).ToArray();
    }

    newMethod.Body.SimplifyBranches();
    newMethod.Body.OptimizeBranches();
}

var injectedHelperMethod = injectedType.Methods.First(m => m.Name == "AfterSetPosition");
var helperCall = targetModule.Import(injectedHelperMethod);

// Insert before every ret:
//   ldarg.0
//   call UnityScaleFix.MainViewFix.AfterSetPosition(object)
//   ret
var rets = setPosition.Body.Instructions
    .Where(i => i.OpCode == OpCodes.Ret)
    .ToList();

if (rets.Count == 0)
    throw new Exception("SetPosition has no ret instructions.");

foreach (var ret in rets)
{
    var instructions = setPosition.Body.Instructions;
    var index = instructions.IndexOf(ret);

    if (index < 0)
        throw new Exception("Could not find ret instruction index.");

    instructions.Insert(index, OpCodes.Ldarg_0.ToInstruction());
    instructions.Insert(index + 1, OpCodes.Call.ToInstruction(helperCall));
}

setPosition.Body.SimplifyBranches();
setPosition.Body.OptimizeBranches();

Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
targetModule.Write(outputPath);

Console.WriteLine("Done.");
Console.WriteLine($"Injected type: UnityScaleFix.MainViewFix");
Console.WriteLine($"Patched ret count: {rets.Count}");