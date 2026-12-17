# TS3 Engine-Bridge — Fase 0 Toolchain & Automação

Scripts e utilitários construídos para a pipeline automatizada de engenharia reversa, extração, decompilação e testes isolados do The Sims 3 (1.67 Steam + compatibilidade 1.69).

## Ferramentas no Diretório

### 1. `tools/ts3_dbpf.py`
Toolkit zero-dependência em Python 3.12 para **DBPF v2.0 + RefPack/QFS + S3SA (`0x073FAA07`)**, com suporte completo ao algoritmo de descriptografia de setores S3SA verificado diretamente na `TS3W.exe` (`0x0076B9D0..0x0076BD27`).

```powershell
$py = "C:\Users\gus\AppData\Local\Programs\Python\Python312\python.exe"

# Listar entradas de um .package
& $py tools\ts3_dbpf.py list "The Sims 3\Game\Bin\gameplay.package"

# Extrair e descriptografar assemblies S3SA (.dll)
& $py tools\ts3_dbpf.py extract-s3sa "The Sims 3\Game\Bin\gameplay.package" extracted\dlls --manifest extracted\s3sa_manifest.json

# Catalogar GameplayData.package e extrair XMLs/ITUNs por filtro
& $py tools\ts3_dbpf.py catalog "The Sims 3\Game\Bin\Gameplay\GameplayData.package" extracted\gameplaydata_catalog.json --extract-xml extracted\xml_tuning --filter Autonomy

# Empacotar um mod S3SA/XML em DBPF v2.0 (usado nos builds da Fase 1+)
& $py tools\ts3_dbpf.py pack build\MyMod.package build\manifest.json
```

### 2. `tools/decompile_all.ps1`
Decompila em lote todas as 7 DLLs principais do jogo usando `ilspycmd 8.2` (`--project --nested-directories -r extracted\dlls`) para `decompiled\cs\<Assembly>\`.

### 3. `tools/ts3_pe_scan.py` & `tools/ts3_mono_scan.py`
Analisadores estáticos PE/x86 para `TS3W.exe`:
- Mapeia a Import Address Table (IAT) completa para alvos Win32 (`SHGetFolderPathW`, `VirtualAlloc`, `CreateFileW`, `ReadFile`, `QueryPerformanceCounter`, `Direct3DCreate9`).
- Mapeia todas as **1.780 `InternalCall`s** registradas entre C# (`ScriptCore`/`SimIFace`) e C++ (`TS3W.exe`), resolvendo tanto callsites diretos quanto tabelas estáticas em `.rdata`/`.data`.
- Verifica unicidade (exatamente 1 hit em `.text`) de assinaturas AOB (Pattern Scanning) com wildcards para resiliência entre patch 1.67 e 1.69.

### 4. `re_ghidra/scripts/MapTS3Engine.java`
Script headless do **Ghidra 12.2** (`tools/ghidra_12.2_PUBLIC/support/analyzeHeadless.bat`) para decompilar os anchors S3SA/Mono e exportar `re_ghidra/ts3_native_map.json`.

### 5. `tools/launch_isolated.ps1`
Lançador de testes isolado em `_test_profile\<clean|benchmark|custom>\`, projetado para trabalhar em conjunto com o hook `SHELL32!SHGetFolderPathW` do `CoreBridge.Native` de forma a nunca tocar nos saves ou mods reais em `Documents\Electronic Arts\The Sims 3`.
