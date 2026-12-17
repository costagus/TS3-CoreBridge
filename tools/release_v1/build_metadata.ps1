# Cecil looks up external enum storage types when rewriting literal fields.
# Only five enum widths and one interface getter are needed on 1.67.2.024037.
# The default get_Target fallback returns Object, while the actual getter returns
# IScriptLogic. Supply its exact signature. No game code, values or resources.
param([string]$CecilPath, [string]$Destination)
[void][Reflection.Assembly]::LoadFrom($CecilPath)
[void][IO.Directory]::CreateDirectory($Destination)
foreach($ref in 'SimIFace','UI'){
    $assemblyName = [Mono.Cecil.AssemblyNameDefinition]::new($ref,[Version]$(if ($ref -eq 'UI') {'1.0.0.0'} else {'1.0.0.50'}))
    $moduleParams = [Mono.Cecil.ModuleParameters]::new()
    $moduleParams.Runtime = [Mono.Cecil.TargetRuntime]::Net_2_0
    $assembly = [Mono.Cecil.AssemblyDefinition]::CreateAssembly($assemblyName,"$ref.dll",$moduleParams)
    $m = $assembly.MainModule
    $types = $m.TypeSystem
    $enum = [Mono.Cecil.TypeReference]::new('System','Enum',$m,$types.CoreLibrary)
    if ($ref -eq 'SimIFace') {
        $proxyType = [Mono.Cecil.TypeDefinition]::new('Sims3.SimIFace','IScriptProxy','Public,Interface,Abstract')
        $logicType = [Mono.Cecil.TypeDefinition]::new('Sims3.SimIFace','IScriptLogic','Public,Interface,Abstract')
        $m.Types.Add($proxyType)
        $m.Types.Add($logicType)
        $proxyType.Methods.Add([Mono.Cecil.MethodDefinition]::new('get_Target','Public,Abstract,Virtual,NewSlot,SpecialName',$logicType))
    }
    $names = if ($ref -eq 'UI') { 'Sims3.UI.Hud.OccultTypes' } else {
        'Sims3.SimIFace.ProductVersion','Sims3.SimIFace.FindGoodLocationBooleans',
        'Sims3.SimIFace.Slot','Sims3.SimIFace.CAS.CASAgeGenderFlags'
    }
    foreach ($n in $names) {
        $split = $n.LastIndexOf('.')
        $decl = [Mono.Cecil.TypeDefinition]::new($n.Substring(0,$split),$n.Substring($split+1),'Public,Sealed',$enum)
        $m.Types.Add($decl)
        $width = if ($decl.Name -eq 'FindGoodLocationBooleans') { $types.Int32 } else { $types.UInt32 }
        $decl.Fields.Add([Mono.Cecil.FieldDefinition]::new('value__','Public,SpecialName,RTSpecialName',$width))
    }
    $writer = [Mono.Cecil.WriterParameters]::new()
    $writer.Timestamp = 0
    $writer.DeterministicMvid = $true
    try { $assembly.Write("$Destination\$ref.dll",$writer) } finally { $assembly.Dispose() }
}
