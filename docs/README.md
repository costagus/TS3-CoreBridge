# Documentação Técnica — Projeto TS3 Engine-Bridge & Suíte Temática 2026

Índice da documentação técnica produzida na **Fase 0 ("Operação Desmontagem & Inteligência")** sobre The Sims 3 `1.67.2.024037` (Steam, todas as 11 EPs + 9 SPs), seguindo a regra **Zero Placebo**.

## Documentos da Fase 0

1. **[00_ARCHITECTURE_OVERVIEW.md](00_ARCHITECTURE_OVERVIEW.md)**  
   Inventário verificado de `TS3W.exe` (PE/seções/SHA-256), arquitetura duas-camadas C++ ↔ Mono, especificação completa e validada do formato binário/criptografia **S3SA (`0x073FAA07`)**, tabela das **10 DLLs extraídas** e **9.778 arquivos `.cs` decompilados**, catálogo de **10.349 recursos** de `GameplayData.package` e layout de isolamento em `_test_profile/`.

2. **[01_NATIVE_MONO_BRIDGE.md](01_NATIVE_MONO_BRIDGE.md)**  
   Mapeamento nativo completo de `TS3W.exe` via **Ghidra 12.2 Headless** (27.164 funções indexadas) + scanner PE/AOB:
   - **6 padrões AOB 100% únicos (`hits = 1`)** resilientes entre patch **1.67 e 1.69** (incluindo `mono_image_open_from_data` @ `0x00E84860` e `mono_add_internal_call` @ `0x00E82550`);
   - Arquitetura pronta do **Pre-Load In-Memory IL-Patcher** com cache SHA-256 (100% compatível com *NRaas ErrorTrap*, *DXVK* e *Smooth Patch*);
   - Mapa dos **1.780 `InternalCall`s** (**1.761 handlers C++ resolvidos**) + tabela IAT Win32 (incluindo `SHELL32!SHGetFolderPathW` @ `0x00F957BC` para isolamento de perfil).

3. **[02_FLAGSHIP1_BOTTLENECK_DOSSIER.md](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md)**  
   Dossiê técnico consolidado dos **3 subagentes de auditoria paralela** sobre o Flagship #1 (`SimFluidity`):
   - **Tick, `AlarmManager`, `EventTracker` & GC Mono (Boehm STW)**;
   - **`Autonomy`, `SimUpdate` (spin-loop LowLOD `Sleep(0u)`, bomba de GC na chuva, `ActionData.Test` sem cache) & `Queries.GetObjects`**;
   - **Routing & Cascatas de *Isla Paradiso* (`Helm.MoveToPort`), *Bridgeport* (9–12× metrô+lobby, deadlock/spin-wait de elevadores) e `GoHome` infinito off-camera**;
   - Lista exata dos **12 pontos P0 do Profiler Zero-Placebo (Fase 1)** e matriz ranqueada **Tier 1 (IL-Patch C#) + Tier 2 (`InternalCall`s C++ multi-thread)** para a Fase 3.

4. **[../tools/README.md](../tools/README.md)**  
   Guia de uso da toolchain CLI (`ts3_dbpf.py`, `decompile_all.ps1`, `ts3_pe_scan.py`, `ts3_mono_scan.py`, `MapTS3Engine.java`, `launch_isolated.ps1`).
