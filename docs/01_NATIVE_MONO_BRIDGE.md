# 01 — Mapeamento Nativo da Ponte C++ ↔ Mono (`TS3W.exe`)

> Referência técnica nativa gerada via **Ghidra 12.2 Headless** (`re_ghidra/project/TS3W_167`, **27.164 funções** indexadas), análise direta de PE/IAT (`tools/ts3_pe_scan.py`) e resolução cruzada de tabelas estáticas (`tools/ts3_mono_scan.py`).  
> Dados brutos completos em `re_ghidra/ts3_mono_bridge.json`, `re_ghidra/ts3_native_map.json` e `re_ghidra/ts3_pe_imports.json`.

---

## 1. Assinaturas AOB Verificadas (Pattern Scanning 1.67 + 1.69)

Todos os alvos abaixo foram validados em toda a seção `.text` (`0x00401000..0x00F94971`) com **exatamente 1 match único (`hits = 1`)** após mascarar deslocamentos relativos (`E8 ?? ?? ?? ??`) e endereços globais (`?? ?? ?? ??`), garantindo resiliência para **1.67 Steam/Disc** e **1.69 EA App**:

| Alvo Nativo | VA (1.67 Steam) | Convenção / Papel | Padrão AOB Único (`hits = 1`) |
|---|---|---|---|
| **`mono_image_open_from_data`** | `0x00E84860` | `MonoImage* __cdecl (char* data, uint32_t data_len, int need_copy, int* status)` — **Hook Principal do Pre-Load IL-Patcher** | `8B 44 24 10 8B 4C 24 0C 8B 54 24 08 6A 00 50 8B 44 24 0C 51 52 50 E8 ?? ?? ?? ?? 83 C4 14 C3` |
| **`mono_add_internal_call`** | `0x00E82550` | `void __cdecl (const char* name, const void* method)` — **Registro de novos `InternalCall`s C++ multi-thread** | `E8 ?? ?? ?? ?? 8B 44 24 08 8B 4C 24 04 6A 00 50 51 E8 ?? ?? ?? ?? 8B 15 ?? ?? ?? ?? 83 C4 04 50 52 E8 ?? ?? ?? ?? 83 C4 10 E9 ?? ?? ?? ??` |
| **`ScriptCore::LoadAssemblyFromResource`** | `0x00D78760` | `MonoImage* __thiscall (void* self, ResourceKey* key)` — Carrega `ScriptResource` (`QueryInterface(0xAAC61B8D)`) e chama `mono_image_open_from_data` | `51 53 55 8B D9 E8 ?? ?? ?? ?? 8B 6C 24 10 6A 00 6A 00 6A 00 6A 00 8D 4C 24 18 C7 44 24 18 00 00 00 00` |
| **Callsite `mono_image_open_from_data`** | `0x00D787B8` | Trecho exato dentro de `LoadAssemblyFromResource` que extrai `[esi+2Ch]` (`data`) e `[esi+30h]` (`data_len`) | `8B 4E 30 8B 46 2C 57 8D 54 24 18 52 6A 01 51 50 E8 ?? ?? ?? ?? 8B F8 83 C4 10` |
| **`ScriptCore::GetOrLoadAssembly`** | `0x00D79C60` | Consulta cache de assemblies carregados (`[esi+0AD0h]`) e delega para `LoadAssemblyFromResource` | `56 57 8B 7C 24 0C 8B F1 57 8D 44 24 10 50 8D 8E D0 0A 00 00 E8 ?? ?? ?? ??` |
| **`ScriptResource::Load` (S3SA Decryptor)** | `0x0076B9D0` | `bool __thiscall` — Descriptografa recurso `0x073FAA07` (S3SA) e preenche `esi+2Ch` (`dllPtr`) / `esi+30h` (`dllLen`) | `81 EC AC 00 00 00 53 8B 9C 24 B4 00 00 00 55 8B E9 6A 01 53 8D 4C 24 1C` |

### Funções Auxiliares Mono Mapeadas (Região `0x00E40000..0x00F90000`)

| Símbolo Mono Estimado | VA (1.67 Steam) | Evidência no Disassembly |
|---|---|---|
| `mono_image_open_from_data_full` | `0x00E84780` | Alvo direto de `0x00E84860` com 5º arg `refonly = 0` (`push 0`) |
| `mono_loader_lock` / `mono_loader_unlock` | `0x00E85020` / `0x00E85030` | Chamados na entrada e saída de `mono_add_internal_call` (`0x00E82550`) |
| `mono_lookup_internal_call` (built-in bsearch) | `0x00E82580` | `bsearch` nas tabelas estáticas `0x010B4EA0` (nomes) / `0x010B5838` (ponteiros) |
| `icall_hash` (global `GHashTable*`) | `[0x011F436C]` | Tabela hash onde `mono_add_internal_call` insere todos os `InternalCall`s da EA |
| `mono_class_vtable` | `0x00EA2AD0` | Chamado em `0x00D79F13` (`SetStaticField`) |
| `mono_class_get_field_from_name` | `0x00E6F720` | Chamado em `0x00D79F20` |
| `mono_vtable_get_static_field_data` | `0x00E9DD40` | Chamado em `0x00D79F33` |
| `VerifyS3SASignature` (`CryptVerifySignatureA`) | `0x00996000` | Decompilado via Ghidra (`FUN_00996000`); chama `FUN_00995b80` que registra chave pública RSA-512 (`0x2BC4F79F`) |

---

## 2. Arquitetura Validada do Pre-Load In-Memory IL-Patcher (Fase 1)

Com o hook validado em `mono_image_open_from_data` (`0x00E84860`), o fluxo do **`Core Bridge`** para coexistência total com **`NRaas ErrorTrap`**, **`DXVK`** e **`Smooth Patch`** fica extremamente limpo e determinístico:

```cpp
// Assinatura exata verificada no disassembly de 0x00D787B8..0x00D787CF e 0x00E84860:
using mono_image_open_from_data_fn = void* (__cdecl*)(
    char* data, uint32_t data_len, int need_copy, int* status);

void* __cdecl Hook_mono_image_open_from_data(
    char* data, uint32_t data_len, int need_copy, int* status)
{
    // 1. Calcular SHA-256 de (data, data_len) — identifica exatamente se o buffer
    //    recebido é Sims3GameplaySystems.dll vanilla, ScriptCore.dll vanilla OU
    //    ScriptCore.dll substituído pelo NRaas ErrorTrap!
    // 2. Checar se há módulos ativos com IL-patches registrados para este assembly.
    // 3. Consultar cache em disco por chave: SHA256(original) + SHA256(patch_manifest).
    //    - Cache HIT  (< 5 ms): lê buffer patcheado pronto.
    //    - Cache MISS (~200 ms, apenas 1º boot ou update): aciona CoreBridge.Patcher
    //      (Mono.Cecil) sobre o buffer exato recebido e salva no cache.
    // 4. Invoca Original_mono_image_open_from_data(patched_ptr, patched_len, /*need_copy=*/1, status)
    //    e libera patched_ptr localmente (need_copy=1 garante que o Mono copia o buffer).
}
```

### Registro de Novos `InternalCall`s C++ Multi-Thread
Usando `mono_add_internal_call` (`0x00E82550`, `__cdecl`), o `CoreBridge.Native` pode registrar funções C++ nativas (ex.: `"CoreBridge.NativeBridge::QuerySimsInRadius"`, `"CoreBridge.NativeBridge::QpcNowTicks"`, `"CoreBridge.NativeBridge::EmitProfileSample"`) **antes ou imediatamente após** o carregamento de `CoreBridge.Managed.dll`, acessíveis a partir de qualquer módulo C# com `[MethodImpl(MethodImplOptions.InternalCall)]` (overhead de nanosegundos, zero `DllImport` marshaling overhead!).

---

## 3. Mapa dos 1.780 `InternalCall`s (`TS3W.exe` ↔ `ScriptCore`)

Foram descobertos **1.780 `InternalCall`s** em `.rdata`, dos quais **1.761** foram resolvidos automaticamente para seus endereços nativos exatos em `.text` (6 via callsites diretos + 1.755 via tabelas estáticas `{ const char* name; void* fn; }` em `.rdata`/`.data`).

### Distribuição por Subsistema (Top 16 Classes)

| Classe Gerenciada | Total de `InternalCall`s | Relevância no Projeto |
|---|---:|---|
| `ScriptCore.World` | 372 | Consultas espaciais, lot/room, `IsObjectOnScreen`, `ArePointsConnectedByLand`, árvores/poças |
| `ScriptCore.CASUtils` | 205 | Compositor de texturas / SimBuilder *(Módulo #3 — CAS & I/O)* |
| `ScriptCore.SocialFeatures` | 205 | Recursos online / SimPort |
| `ScriptCore.UIManager` | 110 | Ponte de UI |
| `ScriptCore.Route` | 96 | Planejamento A\* nativo (`Route_Plan`, `Route_Replan`, `Route_BeginFollowing*`) *(Flagship #1)* |
| `ScriptCore.GameUtils` | 86 | Utilitários de estado e clock |
| `ScriptCore.UserToolUtils` | 66 | Build/Buy |
| `ScriptCore.RouteManager` | 62 | Portais, locks, obstáculos, `OnExitBuildBuy`, `RoutingBlockerCheck2d` *(Flagship #1)* |
| `ScriptCore.DownloadContent` | 61 | Conteúdo instalado / Store |
| `ScriptCore.CameraController` | 44 | Câmera / LOD |
| `ScriptCore.ThumbnailManager` | 39 | Geração de thumbnails / SNAP *(Módulo #2 — Memória)* |
| `ScriptCore.Simulator` | 31 | Scheduler cooperativo, `Sleep`, `Wake`, `AddObject`, `GetUsedBytes` *(Flagship #1)* |
| `ScriptCore.Objects` | 21 | Posição/rotação (`Objects_GetPosition` — hotspot de P/Invoke no Autonomy!) *(Flagship #1)* |
| `ScriptCore.LoadSaveManager` | 17 | `SaveGame`, `SaveWorld`, `LoadGame` *(Módulo #2 — Anti-Erro 12)* |
| `ScriptCore.Queries` | 10 | `Query_GetObjects*`, `Query_CountObjects*` *(Flagship #1 — Spatial Grid C++)* |
| `ScriptCore.ProfilerUtils` | 5 | Stubbed em `0x00C0FD60` no binário retail |

### Tabela de Handlers Nativos Críticos (Flagship #1 + Módulo #2)

| `InternalCall` (`ScriptCore`) | VA C++ Nativo (1.67) | Uso na Fase 1 / Fase 3 |
|---|---|---|
| `Simulator::Simulator_SleepImpl` | `0x0076CB30` | Medição/controle de yields e wake-ups de tarefas cooperativas |
| `Simulator::Simulator_WakeImpl` | `0x0076D0E0` | Rastreio de acordar threads (`FollowRouteAction`, eventos) |
| `Simulator::Simulator_AddObjectImpl` | `0x0076CCE0` | Registro de novos objetos/tasks no simulador |
| `Simulator::Simulator_GetCurrentTaskImpl` | `0x0076CCC0` | Identificação de task ativa (chamado em todo `Simulator.Sleep`) |
| `Simulator::Simulator_GetUsedBytesImpl` | `0x0076CD00` | Leitura direta do heap Mono usado (métrica de pressão do GC Boehm!) |
| `Queries::Query_GetObjectsOnLot` | `0x007496E0` | Substituível / instrumentável para `Lot.GetObjectsInRoom<T>` |
| `Queries::Query_GetObjectsInRange` | `0x00749DD0` | Alvo principal do Spatial Hash Grid C++ (`ReactionBroadcaster`, `PushSims`, ambiente) |
| `Queries::Query_CountObjectsOnLot` | `0x00749770` | Hotspot de `AllLotsWithoutCommonExceptions` (`UnchartedIslandMarker`) |
| `Queries::Query_GetGlobalObjects` | `0x0074A0C0` | Consultas globais pesadas (`Urnstone`, `IStation`) |
| `Route::Route_CreateRoute` | `0x007615D0` | Criação de handle nativo de rota |
| `Route::Route_PlanFromPoint` | `0x0074C820` | Planejamento A\* nativo (ponto inicial explícito) |
| `Route::Route_Replan` | `0x00765550` | Replanejamento síncrono (hotspot de bloqueios/barcos/metrô) |
| `Route::Route_ReplanFromPosition` | `0x00765160` | Replanejamento a partir de posição |
| `Route::Route_FindObstaclesForSimAlongRoute` | `0x007538C0` | Chamado todo ciclo em `ObstacleEncounteredRouteInterruptAction` |
| `Route::Route_BeginFollowingRouteAnimationSpec` | `0x00758B50` | Início do steering nativo |
| `LoadSaveManager::LoadSaveManager_SaveGame_Impl` | `0x00742AA0` | Ponto de blindagem futura contra Erro 12 *(Módulo #2)* |
| `LoadSaveManager::LoadSaveManager_SaveWorld` | `0x00742B10` | Serialização de mundo / pico de VA 32-bit *(Módulo #2)* |

---

## 4. Tabela IAT Win32 (Isolamento de Perfil, Telemetria & Memória 32-bit)

Extraída de `TS3W.exe` (24 DLLs importadas; lista completa em `re_ghidra/ts3_pe_imports.json`):

| DLL & Função Win32 | Endereço IAT (1.67) | Aplicação no `Core Bridge` |
|---|---|---|
| `SHELL32.dll!SHGetFolderPathW` | `0x00F957BC` | **Isolamento de Perfil (`_test_profile/`)**: quando `TS3_COREBRIDGE_PROFILE_DIR` estiver definida, redireciona `CSIDL_PERSONAL` sem tocar no Registro do Windows nem nos saves reais do usuário. |
| `KERNEL32.dll!QueryPerformanceCounter` | `0x00F953B8` | Timers de microssegundos no Profiler Zero-Placebo (C++ e exposto via `InternalCall` para C#). |
| `KERNEL32.dll!QueryPerformanceFrequency` | `0x00F953C0` | Conversão de ticks QPC → ms/µs. |
| `KERNEL32.dll!VirtualAlloc` / `VirtualFree` / `VirtualQuery` | `0x00F95260` / `0x00F9525C` / `0x00F9514C` | Monitoramento em tempo real de **Virtual Address Space 32-bit** (total alocado + maior bloco livre contíguo = alerta precoce de Erro 12 já no dashboard da Fase 1!). |
| `KERNEL32.dll!HeapAlloc` / `HeapFree` | `0x00F95248` / `0x00F953BC` | Telemetria de heap nativo *(uso sob demanda em diagnóstico)*. |
| `KERNEL32.dll!CreateFileW` / `ReadFile` / `WriteFile` | `0x00F95350` / `0x00F95394` / `0x00F95390` | Telemetria de I/O DBPF (Fase 1) e futuro cache externo no Sidecar 64-bit *(Módulo #3)*. |
| `KERNEL32.dll!Sleep` | `0x00F95110` | Diagnóstico de frame pacing e detecção de compatibilidade com Smooth Patch. |
| `d3d9.dll!Direct3DCreate9` | `0x00F95A58` | Apenas referência — **não** hookaremos `Present`/`Reset` na Fase 1 para manter 100% zero-conflito com **DXVK** e **ReShade**. |

---

## 5. Coexistência com `Apex Radiance`, `Smooth Patch`, `MonoPatcher` e `DXVK` (Design de Carregamento)

1. **Formato do binário nativo**: `CoreBridge.Native.asi` (DLL Win32 x86 compilada com MSVC 14.44 + `MinHook`).
2. **Carregamento sem conflito**:
   - **Se o jogador usa `Apex Radiance` ou `Smooth Patch 2.x`**: o ASI loader já presente carrega `CoreBridge.Native.asi` automaticamente; nosso `DllMain` usa um *Named Mutex* / flag em processo para garantir inicialização única.
   - **Se o jogador NÃO usa ASI loader externo**: fornecemos um proxy leve `version.dll` (encaminhando todas as exports para `%SystemRoot%\SysWOW64\version.dll`) que carrega `CoreBridge.Native.asi` — **zero colisão** com `d3d9.dll` (DXVK / RTX Remix) nem com `ddraw.dll`!
3. **Detecção de coexistência em runtime**: checamos `GetModuleHandleA("ApexRadiance.asi")`, `GetModuleHandleA("TS3Patch.asi")` e `GetModuleHandleA("MonoPatcher.asi")` no boot, **nunca** hookamos D3D9 (`Present`/`Reset`) nem sobrescrevemos TPS/alocador/I/O já gerenciados pelo Apex Radiance ou Smooth Patch, focando exclusivamente na nossa ponte C++ ↔ Mono, Pre-Load IL-Patching, Spatial Grid/Batch `InternalCall`s e Profiler externo.
