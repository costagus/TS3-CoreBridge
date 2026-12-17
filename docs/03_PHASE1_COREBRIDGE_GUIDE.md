# 03 — Guia da Fase 1: Build, Instalação Isolada & Benchmark Zero-Placebo (`CoreBridge` + `Companion64`)

> **Escopo**: Este guia cobre a compilação dos 4 componentes da **Fase 1** (`CoreBridge.Native`, `CoreBridge.Patcher`, `CoreBridge.Managed` + `.package` e `Companion64`), a instalação em perfis estritamente isolados (`_test_profile\clean` e `_test_profile\benchmark`), a coexistência com mods/injetores existentes e a execução do primeiro benchmark de baseline para a Fase 2.

---

## 1. Pré-requisitos & Toolchain Verificada

Todos os caminhos abaixo foram verificados diretamente neste workspace:

| Componente | Ferramenta / Caminho Verificado | Observações |
|---|---|---|
| **MSVC x86 (14.44)** | `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Tools\MSVC\14.44.35207\bin\Hostx64\x86\cl.exe` | Ativar ambiente x86 via `vcvarsall.bat amd64_x86` (compatível com `Hostx64\x86\cl.exe`, evitando erro `LNK1101` de mismatch de `MSPDB140` em `Hostx86`; Windows SDK `10.0.22621.0` / `10.0.26100.0`). |
| **CMake** | `C:\Program Files\CMake\bin\cmake.exe` | Gera build Ninja x86. |
| **Ninja** | `C:\Users\gus\AppData\Local\Microsoft\WinGet\Packages\Ninja-build.Ninja_Microsoft.Winget.Source_8wekyb3d8bbwe\ninja.exe` | Incluído no `PATH` ou invocado diretamente. |
| **.NET SDK 8.0.428** | `C:\Program Files\dotnet\dotnet.exe` | `Microsoft.AspNetCore.App.Ref 8.0.34` local; `Mono.Cecil.dll` (`0.11.4.0`) local em `ilspycmd 8.2.0.7535` (zero NuGet online). |
| **CSC CLR 2.0** | `C:\Windows\Microsoft.NET\Framework\v2.0.50727\csc.exe` (fallback `v4.0.30319\csc.exe`) | O script `src/CoreBridge.Managed/build.ps1` tenta `v2.0.50727\csc.exe` primeiro e faz fallback limpo para `C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /langversion:ISO-2 /noconfig /nostdlib` contra `extracted\dlls\` caso `v2.0.50727\csc.exe` falhe em hosts Windows modernos — produzindo sempre um assembly `v2.0.50727` verificado. |
| **Python 3.12** | `C:\Users\gus\AppData\Local\Programs\Python\Python312\python.exe` | Sempre usar este executável (nunca o alias `WindowsApps\python.exe`). |

> **Nota para shells sandboxed / offline**: caso `%APPDATA%\NuGet` tenha restrição de acesso no shell, redirecione `APPDATA` e `DOTNET_CLI_HOME` antes de chamar `dotnet`:
> ```powershell
> $env:APPDATA = "$env:TEMP\cb_appdata"
> $env:DOTNET_CLI_HOME = "$env:TEMP\cb_dotnet"
> ```

---

## 2. Compilação dos 4 Projetos (Release)

Execute os comandos a partir da raiz do repositório (`c:\Users\gus\Documents\redesneurais`):

### 2.1 `CoreBridge.Native` (Win32 x86 — `CoreBridge.Native.asi` + `version.dll`)
```powershell
cmd /c '"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvarsall.bat" amd64_x86 && "C:\Program Files\CMake\bin\cmake.exe" -S src/CoreBridge.Native -B build/native-x86 -G Ninja -DCMAKE_BUILD_TYPE=Release && "C:\Program Files\CMake\bin\cmake.exe" --build build/native-x86'
```
Saídas geradas em `build/native-x86/`:
- `CoreBridge.Native.asi` — hook AOB em `mono_image_open_from_data` + `mono_add_internal_call`, hook IAT em `SHELL32!SHGetFolderPathW`, registro de `InternalCall`s, sampler 32-bit VA + `mono_gc_get_used_size` e servidor Named Pipe `\\.\pipe\TS3CoreBridgeTelemetry`.
- `version.dll` — proxy leve que encaminha todas as exports para `%SystemRoot%\SysWOW64\version.dll` e carrega `CoreBridge.Native.asi` quando não há ASI loader externo.

### 2.2 `CoreBridge.Patcher` (.NET 8 + `Mono.Cecil`)
```powershell
& "C:\Program Files\dotnet\dotnet.exe" build src/CoreBridge.Patcher/CoreBridge.Patcher.csproj -c Release
```
Saídas geradas em `src/CoreBridge.Patcher/bin/Release/net8.0/`:
- `CoreBridge.Patcher.exe` / `CoreBridge.Patcher.dll`
- `corebridge_patches.json` (manifesto declarativo dos 12 grupos / 24 probes `ProbeId 1..24`)
- `Mono.Cecil.dll` e `Mono.Cecil.Rocks.dll`

### 2.3 `CoreBridge.Managed` (CLR 2.0 `NoStdLib=true` + DBPF `.package`)
```powershell
powershell -ExecutionPolicy Bypass -File src/CoreBridge.Managed/build.ps1
& "C:\Users\gus\AppData\Local\Programs\Python\Python312\python.exe" src/CoreBridge.Managed/pack_managed.py
```
O `build.ps1` tenta compilar com `v2.0.50727\csc.exe` primeiro e, caso falhe ao iniciar em hosts Windows modernos, realiza fallback automático para `C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe /langversion:ISO-2 /noconfig /nostdlib` contra `extracted\dlls\`, validando no cabeçalho PE/BSJB que a DLL resultante é estritamente `v2.0.50727`.

Saídas geradas em `build\managed\`:
- `build\managed\CoreBridge.Managed.dll` (compilada contra CLR 2.0 `extracted\dlls\mscorlib.dll`, `ScriptCore.dll` e `SimIFace.dll`)
- `build\managed\CoreBridge.Managed.package` (DBPF v2.0 contendo o recurso `S3SA` `0x073FAA07` e o `_XML` `0x0333406C` com `kInstantiator = True` para ativação automática via `TuningControl`)

### 2.4 `Companion64` (.NET 8 x64 — Dashboard Web & Exportador)
```powershell
& "C:\Program Files\dotnet\dotnet.exe" build src/Companion64/Companion64.csproj -c Release
```
Saídas geradas em `src/Companion64/bin/Release/net8.0/`:
- `Companion64.exe` / `Companion64.dll` (processo 64-bit fora do espaço de endereçamento 32-bit da `TS3W.exe`).

### 2.5 Suíte de Testes Automatizados da Fase 1 (Offline / Smoke)
```powershell
powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1
```
Valida offline o IL-Patching sobre `extracted\dlls\`, cache SHA-256 (`cache hit < 10 ms`), scanner AOB/PE nativo, isolamento de `SHGetFolderPathW`, fluxo Named Pipe → `Companion64` → `/api/telemetry` e exportação CSV/JSON.

---

## 3. Instalação Isolada em `_test_profile\` (Zero Toque em `Documents`)

> **Invariante de Segurança**: **Nunca** modifique nem aponte o jogo para `Documents\Electronic Arts\The Sims 3` durante testes. O script `tools/launch_isolated.ps1` define `TS3_COREBRIDGE_PROFILE_DIR` para redirecionar `CSIDL_PERSONAL` (`0x0005` / `0x8005`) via hook IAT em `SHELL32!SHGetFolderPathW` dentro de `_test_profile\<Perfil>\Documents\`.

### 3.1 Estrutura dos Perfis
Primeiro execute um dry-run para garantir que a árvore de pastas e o `Resource.cfg` existam em ambos os perfis:
```powershell
powershell -ExecutionPolicy Bypass -File tools/launch_isolated.ps1 -Profile clean -DryRun
powershell -ExecutionPolicy Bypass -File tools/launch_isolated.ps1 -Profile benchmark -DryRun
```
Isso cria:
- `_test_profile\clean\Documents\Electronic Arts\The Sims 3\{Mods\Packages, Saves}` — **baseline limpo** (sem mods de gameplay externos; apenas o `CoreBridge.Managed.package` quando desejar testar módulos gerenciados).
- `_test_profile\benchmark\Documents\Electronic Arts\The Sims 3\{Mods\Packages, Saves}` — **perfil de stress/benchmark** (para saves populosos como *Isla Paradiso* / *Bridgeport* e mods como *NRaas ErrorTrap* / *Overwatch*).

### 3.2 Staging dos Binários em `The Sims 3\Game\Bin`
Copie os artefatos nativos e o patcher para o diretório `Game\Bin\` da cópia isolada (`The Sims 3\Game\Bin\`, **não** sobrescrevendo DLLs originais do jogo):
1. Copie `build\native-x86\CoreBridge.Native.asi` → `The Sims 3\Game\Bin\CoreBridge.Native.asi`.
2. Se **não** houver ASI loader ativo (`ApexRadiance.asi` / `TS3Patch.asi`), copie também `build\native-x86\version.dll` → `The Sims 3\Game\Bin\version.dll`.
3. Copie `src\CoreBridge.Patcher\bin\Release\net8.0\corebridge_patches.json` → `The Sims 3\Game\Bin\corebridge_patches.json`.
4. Copie o conteúdo de `src\CoreBridge.Patcher\bin\Release\net8.0\` → `The Sims 3\Game\Bin\CoreBridge.Patcher\`.

Variáveis de ambiente opcionais reconhecidas pelo `CoreBridge.Native`:
- `TS3_COREBRIDGE_PROFILE_DIR` — diretório raiz de `Documents` isolado (definido automaticamente por `tools/launch_isolated.ps1`).
- `TS3_COREBRIDGE_CACHE_DIR` — sobrescreve a pasta do cache SHA-256 (padrão: `<TS3_COREBRIDGE_PROFILE_DIR>\CoreBridgeCache` quando isolado, ou `<Game\Bin>\CoreBridgeCache`).
- `TS3_COREBRIDGE_MANIFEST` — caminho alternativo para `corebridge_patches.json`.
- `TS3_COREBRIDGE_PATCHER_EXE` — caminho alternativo para `CoreBridge.Patcher.exe`.
- `TS3_COREBRIDGE_PIPE_NAME` — pipe de telemetria (padrão: `\\.\pipe\TS3CoreBridgeTelemetry`).

### 3.3 Instalação do `CoreBridge.Managed.package`
Copie `build\managed\CoreBridge.Managed.package` para:
- `_test_profile\clean\Documents\Electronic Arts\The Sims 3\Mods\Packages\CoreBridge.Managed.package`
- `_test_profile\benchmark\Documents\Electronic Arts\The Sims 3\Mods\Packages\CoreBridge.Managed.package`

Para preparar o perfil `benchmark`, copie seus saves de teste (*Isla Paradiso*, *Bridgeport*, save multi-geração) para `_test_profile\benchmark\Documents\Electronic Arts\The Sims 3\Saves\` e quaisquer mods de referência (ex.: *NRaas ErrorTrap*) para `_test_profile\benchmark\Documents\Electronic Arts\The Sims 3\Mods\Packages\`.

---

## 4. Coexistência com `ApexRadiance`, `Smooth Patch`, `MonoPatcher`, `NRaas ErrorTrap` e `DXVK`

1. **Inicialização Única (Single-Instance Guard)**: `CoreBridge.Native.asi` adquire o mutex nomeado `Local\TS3CoreBridgeNative_<pid>` e uma guarda atômica em processo. Mesmo que tanto um ASI loader externo quanto `version.dll` tentem carregá-la, a inicialização roda apenas uma vez (e fora do `Loader Lock` via thread dedicada).
2. **Detecção Não-Invasiva (`ApexRadiance.asi` / `TS3Patch.asi` / `MonoPatcher.asi`)**: no boot, o `CoreBridge.Native` detecta os módulos carregados via `GetModuleHandleA` e publica as flags no pacote `SessionMeta` enviado ao `Companion64`. Ele **nunca** faz hook em `d3d9.dll` (`Present`/`Reset`) nem sobrescreve hooks de TPS, alocador ou I/O.
3. **Coexistência com `DXVK` / ReShade**: como o proxy opcional utiliza `version.dll` (e não `d3d9.dll`) e o frame-tick vem do `InternalCall` `AlarmManager.Simulate()` (`EmitFrameTick`), não há conflito com `d3d9.dll` do DXVK.
4. **Coexistência com `NRaas ErrorTrap` e outros Core Mods**: o hook em `mono_image_open_from_data` recebe o buffer exato já substituído em memória (seja `ScriptCore.dll` vanilla ou `ScriptCore.dll` do *ErrorTrap*). A chave de cache `SHA256(original_buffer) + "_" + SHA256(manifest)` diferencia automaticamente os dois hashes e aplica os 24 pontos de instrumentação com `need_copy=1`. Caso algum mod altere a assinatura de um método específico, o `CoreBridge.Patcher` registra um aviso e ignora apenas aquele alvo sem corromper o IL.

---

## 5. Executando o `Companion64` & Primeiro Benchmark Isolado (Fase 2)

### 5.1 Iniciar o `Companion64`
Em um terminal separado (64-bit, fora do processo do jogo):
```powershell
& "src\Companion64\bin\Release\net8.0\Companion64.exe" --port 5064 --export-dir reports
```
Parâmetros e variáveis suportados:
- `--pipe` / `TS3_COREBRIDGE_PIPE_NAME` (padrão: `\\.\pipe\TS3CoreBridgeTelemetry`)
- `--port` / `TS3_COREBRIDGE_HTTP_PORT` (padrão: `5064`, escuta em `http://127.0.0.1:5064`)
- `--export-dir` / `TS3_COREBRIDGE_EXPORT_DIR` (padrão: `reports`)
- `--export-on-exit <label>` (opcional: exporta automaticamente ao encerrar com `Ctrl+C`)

Abra **`http://127.0.0.1:5064`** no navegador para acompanhar o dashboard ao vivo:
- **Conexão & Metadados**: estado do Named Pipe (reconexão automática a cada `500 ms`), PID, perfil, mundo e flags de coexistência.
- **Frame Pacing (Zero D3D9 Hook)**: `P50`, `P95`, `P99` e **1% Low** (média aritmética do pior 1% das amostras de `frameTimeMs`), tanto na janela rolante quanto na sessão inteira, além de wakeups `LowLOD` vs `HighLOD`.
- **Memória 32-bit VA & GC Boehm**: VA comprometida (`MB`), VA livre total (`MB`), **maior bloco contíguo livre** (`MB`, indicador precoce de risco de Erro 12), heap Mono usado (`MB`) e taxa de alocação positiva (`sum(max(0, curr - prev)) / elapsedSec`, evitando valores negativos após coletas do GC).
- **Top-N Hotspots (`ProbeId 1..24`)**: tempo total, tempo exclusivo, contagem de chamadas, média e máximo por chamada (`ms`).
- **Routing & Spin-Waits**: taxa de falha de `Route.Plan`/`Replan`, eventos `RouteFail`, tempestades de `GoHome`, eventos de casa-barco (*Isla Paradiso*), checagens de metrô e spin-waits de elevador (*Bridgeport*), além de falhas fora da câmera.

### 5.2 Rodar o Jogo Isolado & Coletar o Baseline
1. Com o `Companion64` rodando, inicie o perfil desejado:
   ```powershell
   # Primeiro teste (perfil limpo)
   powershell -ExecutionPolicy Bypass -File tools/launch_isolated.ps1 -Profile clean

   # Ou benchmark em save populoso (Isla Paradiso / Bridgeport)
   powershell -ExecutionPolicy Bypass -File tools/launch_isolated.ps1 -Profile benchmark
   ```
2. No primeiro boot após alteração de DLL ou de `corebridge_patches.json`, o cache é aquecido (`~200 ms`); nos boots seguintes, o hit de cache SHA-256 ocorre em **`< 10 ms`**.
3. Carregue o save alvo e deixe a simulação correr em velocidade normal (`1x` ou `3x`) durante uma janela padronizada (ex.: **3 a 5 minutos** incluindo transições de `00:00` e `03:00` sim-time).

### 5.3 Exportar Relatórios Padronizados (Before vs. After)
Clique em **Export Summary JSON** / **Export Hotspots CSV** / **Export Frames CSV** no dashboard (`http://127.0.0.1:5064`), ou dispare via PowerShell:
```powershell
# Exporta baseline completo (grava reports\baseline_summary.json, baseline_hotspots.csv e baseline_frames.csv)
Invoke-RestMethod "http://127.0.0.1:5064/api/export?format=json&label=baseline" | Out-Null
Invoke-WebRequest "http://127.0.0.1:5064/api/export?format=csv&label=baseline&table=hotspots" -OutFile "reports\baseline_hotspots.csv"
Invoke-WebRequest "http://127.0.0.1:5064/api/export?format=csv&label=baseline&table=frames" -OutFile "reports\baseline_frames.csv"
```
> **Validação de `label`**: apenas caracteres `[A-Za-z0-9_-]` (1 a 64 caracteres) são aceitos; qualquer outro caractere ou tentativa de path traversal retorna HTTP `400`.

Na **Fase 3** (`SimFluidity`), após ativar as otimizações, repita exatamente o mesmo roteiro usando `label=after_simfluidity` e compare diretamente:
- `reports\baseline_summary.json` vs. `reports\after_simfluidity_summary.json` (`frameStats.p50Ms`, `p95Ms`, `p99Ms`, `onePercentLowMs`, `memoryStats.minLargestFreeMb`, `avgMonoBytesPerSec`, `routeSummary`)
- `reports\baseline_hotspots.csv` vs. `reports\after_simfluidity_hotspots.csv`
- `reports\baseline_frames.csv` vs. `reports\after_simfluidity_frames.csv`
