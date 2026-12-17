# 00 — Visão Geral da Arquitetura & Inventário da Fase 0 (TS3 1.67 Steam)

> Documentação técnica de referência gerada diretamente da instalação isolada em `The Sims 3/` (Zero Placebo — todos os hashes, offsets, tamanhos e contagens verificados diretamente nos binários e arquivos extraídos).

---

## 1. Alvo Binário & Instalação

| Propriedade | Valor Verificado |
|---|---|
| **Versão do Jogo** | `1.67.2.024037` (`Code:0.Steam-0.0.32`) |
| **Executável Principal** | `The Sims 3\Game\Bin\TS3W.exe` (`14.510.400` bytes) |
| **Arquitetura PE** | `x86` 32-bit (`Machine: 0x014C`), `LargeAddressAware: True` (`Characteristics: 0x0123`) |
| **ImageBase** | `0x00400000` |
| **SHA-256 (`TS3W.exe`)** | `10B2423E2368E161774462B0EF1960231AD0AF298D564A7BB6A6E78C5E880609` |
| **Expansões / Stuff Packs** | Coleção Completa: `EP1`–`EP11` (todas as 11) + `SP1`–`SP9` (todos os 9) |
| **Estado de `Game\Bin`** | Limpo (sem Smooth Patch / DXVK / ASI loader pré-injetado) |

### Layout das Seções PE de `TS3W.exe`

| Seção | Virtual Address (VA) | Virtual Size | File Offset | Raw Size | Conteúdo Principal |
|---|---|---|---|---|---|
| `.text` | `0x00401000` | `0x00B93971` | `0x00001000` | `0x00B94000` | Engine C++ (`0x00401000..0x00E40000`) + VM Mono estática (`~0x00E40000..0x00F94971`) |
| `.rdata` | `0x00F95000` | `0x001B0389` | `0x00B95000` | `0x001B1000` | IAT (`0x00F95000+`), RTTI, strings ASCII `ScriptCore.*::*`, tabelas de `InternalCall`s |
| `.data` | `0x01146000` | `0x000EE384` | `0x00D46000` | `0x0006A000` | Globais nativos, hash table de `InternalCall`s (`0x011F436C`), singletons |
| `.tls` | `0x01235000` | `0x00000009` | `0x00DB0000` | `0x00001000` | Thread-local storage |
| `.rsrc` | `0x01236000` | `0x00023468` | `0x00DB1000` | `0x00024000` | Recursos Win32 / manifesto / versão |

---

## 2. Arquitetura em Duas Camadas do The Sims 3

O The Sims 3 opera dividido por uma fronteira estrita entre **Engine C++ Nativa (`TS3W.exe`)** e **Simulação Gerenciada C# (CLR 2.0 / Mono embutido)**:

1. **Camada Nativa (`TS3W.exe`, x86 C++)**:
   - Renderização Direct3D 9 (`d3d9.dll!Direct3DCreate9`), streaming de arquivos DBPF v2.0 + descompressão RefPack/QFS, carregamento/descriptografia de recursos `S3SA` (`0x073FAA07`), pathfinding de baixo nível (navmesh/routing graph), animação (Granny/SACS/Jazz), persistência binária e a **VM Mono embutida estaticamente** (sem `mono.dll` externa; GC não-geracional estilo Boehm).
   - Expõe **1.780 `InternalCall`s** (dos quais **1.761** já estão mapeados para seus handlers C++ exatos em `re_ghidra/ts3_mono_bridge.json`) para a camada gerenciada via `mono_add_internal_call` (`0x00E82550`).
2. **Camada Gerenciada (C# CLR 2.0 sobre `mscorlib.dll` próprio da EA)**:
   - Toda a lógica de gameplay, `AlarmManager`, `Autonomy`, `EventTracker`, `StoryProgression`, `LotManager`, orquestração de rotas (`RoutingComponent`, barcos, elevadores) e `UI` roda em **co-rotinas cooperativas single-thread** agendadas pelo `ScriptCore.Simulator`.
   - **Restrição crítica de build**: mods C# precisam ser compilados com `NoStdLib=true` mirando **CLR 2.0** contra o `mscorlib.dll` extraído de `simcore.package` (e referências em `extracted/dlls/`).

---

## 3. Formato Binário S3SA (`0x073FAA07`) — Verificado na `TS3W.exe`

O formato de armazenamento das DLLs oficiais dentro de `simcore.package`, `gameplay.package` e `scripts.package` foi verificado diretamente na função `ScriptResource::Load` (`0x0076B9D0..0x0076BD27`) da `TS3W.exe`:

```text
[uint8]   version          (1 = simcore; 2 = gameplay/scripts com string de versão)
[if v==2] uint32 charCount + UTF-16LE gameVersion ("0.0.0.32")
[uint32]  keyId            (0x2BC4F79F = chave pública RSA-512 embutida em 0x00995E2A)
[byte[64]] rsaSignature    (assinatura RSA-512 da tabela de chaves)
[uint16]  sectorCount      (tamanho final da DLL = sectorCount * 512 bytes)
[uint64[sectorCount]] keyTable (kt_len = sectorCount * 8 bytes):
    - bit 0 == 1 -> setor de 512 bytes todo zerado (omitido do payload em disco)
    - bit 0 == 0 -> setor de 512 bytes cifrado presente sequencialmente no payload
[payload] setores não-zerados de 512 bytes
```

**Algoritmo de descriptografia (`0x0076BC09..0x0076BD05`)**:
```c
uint32_t ebp = sum_low32(keyTable[0..sectorCount-1]) & (kt_len - 1);
for (int i = 0; i < sectorCount; i++) {
    if ((keyTable[i] & 1) == 1) {
        memset(out + i * 512, 0, 512);
    } else {
        for (int j = 0; j < 512; j++) {
            uint8_t c = out[i * 512 + j];
            out[i * 512 + j] = c ^ keyTable_bytes[ebp];
            ebp = (ebp + c) % kt_len;
        }
    }
}
```
> Implementado e validado com 10/10 assemblies descriptografadas perfeitamente em `tools/ts3_dbpf.py`. Para empacotar mods próprios (não assinados pela EA), `keyTable` zerada + setores alinhados a 512 bytes são aceitos diretamente pelo jogo.

---

## 4. Inventário Completo de Assemblies Extraídas & Decompiladas

Todas as 10 assemblies centrais foram extraídas para `extracted/dlls/` (metadados completos em `extracted/s3sa_manifest.json`) e todas as 7 DLLs do jogo foram decompiladas com `ilspycmd 8.2.0.7535` para `decompiled/cs/` (**9.778 arquivos `.cs`** no total):

| Assembly | Pacote Fonte | Instance ID (`S3SA`) | Tamanho DLL | Arquivos `.cs` | SHA-256 (prefixo) |
|---|---|---|---:|---:|---|
| **`Sims3GameplaySystems.dll`** | `gameplay.package` | `0x03D6C8D903CE868C` | 13.873.152 B | **3.951** | `1e323c53399b...` |
| **`Sims3GameplayObjects.dll`** | `gameplay.package` | `0xB9C90FDC6793BC0A` | 7.626.752 B | **4.103** | `ac78fb17e0f6...` |
| **`UI.dll`** | `gameplay.package` | `0xF7C3ADE896D4E765` | 3.014.656 B | **888** | `212c119ecb7e...` |
| **`Sims3StoreObjects.dll`** | `Game\Bin\Gameplay\` *(override)* | `0x0CAE1C361E05B2B3` | 1.243.456 B | **80** | `8ff310620877...` *(pkg)* |
| **`SimIFace.dll`** | `scripts.package` | `0xC356DF69B70ADD42` | 618.496 B | **564** | `f810e3c2e8be...` |
| **`ScriptCore.dll`** | `scripts.package` | `0x78CF6CF5304D0C4F` | 430.080 B | **111** | `d819df03e3e6...` |
| **`Sims3Metadata.dll`** | `scripts.package` | `0x600F9EA1DDC99FB1` | 143.360 B | **81** | `da2711bff553...` |
| `mscorlib.dll` | `simcore.package` | `0x28EE9D383A73463E` | 851.968 B | *(BCL ref)* | `f19d8336081c...` |
| `System.Xml.dll` | `simcore.package` | `0x6AC101133051BEF1` | 671.744 B | *(BCL ref)* | `eb442502804c...` |
| `System.dll` | `simcore.package` | `0x342EE04373CF1E1C` | 176.128 B | *(BCL ref)* | `195b4afca491...` |

### Catálogo de Tuning (`GameplayData.package`)
- **Total de recursos catalogados**: **10.349** (**10.345** nomeados via `_KEY` `0x0166038C`) em `extracted/gameplaydata_catalog.json`.
- **XMLs/ITUNs de referência extraídos**: 36 arquivos iniciais de `Autonomy`, `Route` e `Simulator` em `extracted/xml_tuning/`.

---

## 5. Isolamento de Perfis de Teste (`_test_profile/`)

Validado em dry-run via `tools/launch_isolated.ps1`:
- `_test_profile\clean\Documents\Electronic Arts\The Sims 3\` (baseline limpo)
- `_test_profile\benchmark\Documents\Electronic Arts\The Sims 3\` (clonagem para NRaas/ErrorTrap + *Isla Paradiso*)
- Na Fase 1, `CoreBridge.Native` fará hook na IAT de `SHELL32.dll!SHGetFolderPathW` (`0x00F957BC`) quando `TS3_COREBRIDGE_PROFILE_DIR` estiver definida, garantindo **zero toque** na pasta real de documentos do usuário.
