# 02 — Dossiê Técnico "Zero Placebo": Gargalos Reais do Flagship #1 (`SimFluidity`)

> Consolidado a partir da auditoria paralela de **3 subagentes especializados** sobre os **9.778 arquivos `.cs` decompilados** de The Sims 3 1.67 (todas as 11 EPs + 9 SPs).  
> **Regra Zero Placebo**: 100% dos achados abaixo possuem evidência verificada de arquivo, classe, método e linha exata no código-fonte decompilado.

---

## Resumo Executivo — O Que Realmente Faz o The Sims 3 Engasgar

A auditoria desmontou 15 anos de especulação e expôs **4 grandes famílias de defeitos reais no código da EA** que se amplificam mutuamente em mundos populosos (*Isla Paradiso*, *Bridgeport* e saves multi-geração):

1. **Pressão Extrema sobre o GC Boehm (Stop-The-World) do Mono 2.x**: O Mono embutido no TS3 usa um coletor **não-geracional conservador**. Loops rodando a **30 Hz** (`Motives.UpdateMotiveLerp`, `Lot.UpdateReactions`) e **6 Hz** (`OpportunityManager.UpdateOpportunities` alocando **8 `List<T>` mesmo com 0 oportunidades!**, `BuffManager`, `MapTagManager`, `GenericManager.List` fazendo boxing de enumeradores), somados à **bomba de GC na chuva/granizo** (`Autonomy.cs:1902` instanciando `InteractionInstance` descartável para cada objeto externo!), geram dezenas de milhares de alocações temporárias por minuto e pausas contínuas de *stop-the-world*.
2. **Spin-Loops & Tempestades Síncronas de Alarme (Freezes de 0,5 s a 3+ s)**:
   - Todos os **100+ NPCs LowLOD** acordam **todo único tick (`Simulator.Sleep(0u)`)** devido a um bug em `SimUpdate.Simulate` (`SimUpdate.cs:146, 281–318`).
   - `AlarmManager.Simulate()` (`AlarmManager.cs:543–614`) não tem **nenhum orçamento de tempo (frame-budget)**, disparando todas as rotinas das **00:00** (`Relationship.DecayAll`, `AppreciationDepreciation`) e **03:00** (`LotManager.CleanUpLotsAndInventories` limpando e consultando todos os lotes e Sims do mundo) em **1 único frame**.
3. **Tempestades de P/Invoke & Varreduras $O(N^2)$ de Mundo/Lote**:
   - `SimDescription.Find` (`SimDescription.cs:6277`) não possui tabela hash: varre todas as famílias da cidade e, quando não encontra (Sim morto/turista/ID antigo), dispara uma query nativa no mundo inteiro (`Queries.GetObjects<Urnstone>()`) — inclusive **dentro do loop de autonomia** (`Autonomy.cs:1882`)!
   - `Lot.GetObjectsInRoom<T>` (`Lot.cs:4290`) ignora o filtro nativo de cômodo e puxa **todos os objetos do lote inteiro** a cada 2 sim-minutos para cada Sim HighLOD interno (`SimUpdate.CalculateSimEnvironmentScore`).
   - `LotManager.AllLotsWithoutCommonExceptions` (`LotManager.cs:377`) executa `lot.CountObjects<UnchartedIslandMarker>()` (P/Invoke) para **cada lote do mundo** em toda leitura da propriedade.
   - `ActionData.Test` (`ActionData.cs:397`) chama `Delegate.CreateDelegate` **sem cache** em todo teste social, e `ActionAvailabilityData.GetInternal` roda reflexão + localização de pie menu **mesmo em autonomia**.
4. **Bugs Estruturais de Routing que Colapsam *Isla Paradiso*, *Bridgeport* e Saves Antigos**:
   - **Isla Paradiso (`Helm.cs:543–549`)**: `Helm.MoveToPort.Run()` chama `houseboat.LeavePort(Actor)` **ignorando o valor de retorno booleano** e revincula `SetPortGangway(gangway)` para um porto distante mesmo quando o barco não conseguiu sair — corrompendo permanentemente o pathing daquela casa-barco!
   - **Bridgeport (`SimRoutingComponent.cs:2210`, `CommonDoor.cs:1374`, `ElevatorInterior.cs:334`)**: `CommonDoor.GetRouteThroughDoor` planeja **3 rotas seguidas** que, multiplicadas pela checagem de metrô (`CheckAndUpdateRouteForStations`, até 4 planos), geram **9 a 12 chamadas síncronas de A\* em C++** para entrar num único prédio! Nos elevadores, `ElevatorPortalComponent.OnPortalStart` roda um **busy-spin `Simulator.Sleep(0u)` todo frame**, sobrescreve um `mFailsafeTime` compartilhado entre todos os Sims do elevador e possui uma *race condition* de 1 tick no lançamento (`mbElevatorReadyForLaunch`).
   - **Tempestade Infinita de `GoHome` + `DoRouteFailureBehavior` (`SimRoutingComponent.cs:1322`, `Core\GoHome.cs:289`, `Sim.cs:48193`)**: NPCs fora da câmera executam **1–3 planos C++ extras** em `DoRouteFailureBehavior` *antes* de checar se estão na tela; e quando a autonomia chama `MakeSimGoHome` (`isAutonomous: false`), `InteractionQueue` limpa o `BlockTime` da casa e dispara **15–17 planos C++ síncronos (30–50 em casas-barco/metrô)** a cada 5 sim-minutos **infinitamente** porque o detector de Sims presos só roda 1× por dia às 03:00 e aborta se o Sim girar 1 mm!

---

## 1. Subsistema A — Tick, `Simulator`, `AlarmManager`, `EventTracker` & GC Mono

| ID | Gravidade | Localização Exata | Causa Raiz Comprovada |
|---|---|---|---|
| **A-01** | **CRÍTICO** | `Sims3GameplaySystems\...\Autonomy\Motives.cs:618–667` (`UpdateMotiveLerp`, `UpdateMotives`) via `SimUpdate.cs:304–313` | `UpdateMotiveLerp` roda a **30 Hz** (todo tick) para o Sim ativo e aloca `new List<Motive>(mMotives.Values)` **a cada frame** apenas para fazer `switch` em 11 `CommodityKind` fixos. `UpdateMotives` repete a mesma cópia em toda atualização de qualquer Sim. |
| **A-02** | **CRÍTICO** | `AlarmManager.cs:543–614` (`Simulate`); `LotManager.cs:600–640` (`CleanUpLotsAndInventories`); `Relationship.cs:1142–1179` (`DecayAll`) | `AlarmManager.Simulate()` drena toda a fila vencida sem limite de ms/frame nem yield. Às **03:00**, `CleanUpLotsAndInventories` executa `MagicallyCleanUp()` (`Lot.cs:7730–7853`) em todos os lotes e varre todos os `Actors` num único frame (freeze de 0,5–3 s). Às **00:00**, `Relationship.DecayAll()` aloca `new List<SimDescription>` para cada Sim da cidade junto com `AppreciationDepreciationCallback` (`GameObject.cs:3357–3387`). |
| **A-03** | **CRÍTICO** | `Lot.cs:8310–8380, 8425–8458` (`Simulate`, `UpdateDetailPriority`, `UpdateReactions`); `ReactionBroadcaster.cs:271–449` | `Lot.UpdateReactions` executa `list.ToArray()` a **30 Hz** em todo lote ativo com broadcaster. Cada pulso de `ReactionBroadcaster` aloca **5 objetos no heap** (`List<CASAgeGenderFlags>`, `Dictionary<ObjectGuid, Sim>`, `Sim[]` via P/Invoke, cópia `new Dictionary`, `ObjectGuid[]`). `UpdateDetailPriority()` itera a família ativa e chama `World.LotSetDetailPriority` todo tick mesmo sem mudança. |
| **A-04** | **ALTO** | `OpportunityManager.cs:2911–3030`; `OpportunityHistory.cs:431–446` via `Autonomy.cs:1014` | Aloca incondicionalmente **8 `List<T>` separadas** (7 + 1) + enumerador encaixotado (`base.List`) a **6 Hz** para o Sim ativo e 1×/sim-min para cada Sim HighLOD, **mesmo com 0 oportunidades ativas/rejeitadas**. |
| **A-05** | **ALTO** | `BuffManager.cs:295–329, 1563–1629`; `GenericManager.cs:14`; `SkillManager.cs:887`; `MapTagManager.cs:849–895` | `GenericManager.List` retorna `ICollection<ValueType>` (interface), forçando **heap-boxing do enumerador de `Dictionary`** em cada `foreach` (`BuffManager`, `SkillManager`, `OpportunityManager`, `Motives`). `BuffManager.UpdateBuffs` copia `mDelayedBuffs` mesmo vazio e `MapTagManager.Update` aloca `new List<MapTag>()` a 6 Hz para o Sim ativo. |
| **A-06** | **MÉDIO-ALTO** | `EventTracker.cs:44–174, 207–222, 261–271`; `EventListener.cs:22–32`; `DreamsAndPromisesManager.cs:826–930` | (1) `SendEvent` aloca `new Event(...)` antes de checar se há listeners; (2) **Leak permanente de listeners**: `EventListener.Key` lê `mScriptObject.Proxy.ObjectId.Value` dinamicamente — se `RemoveListener` ocorrer após `Dispose()` zerar `Proxy`, busca o bucket `0uL` e vaza o listener no bucket original; (3) `ProcessEvent` dispara `DreamsAndPromisesManager.Update()` síncrono alocando 5 coleções e removendo índice `0` (`O(N)` shift). |
| **A-07** | **MÉDIO** | `Autonomy.cs:999`; `SeasonsManager.cs:4519–4548`; `SimIFace\Simulator.cs:452–456` | Sim ativo ignora gate de 1 sim-min em `Autonomy.Update()` (roda 10 sub-managers a 6 Hz); `SeasonsManager.Simulate()` roda a **30 Hz** (`Sleep(0u)`) atualizando clima todo frame; `Simulator.Sleep` dispara um P/Invoke extra (`CheckYieldingContext`) antes de cada `Simulator_SleepImpl`. |

> [!NOTE]
> **Verificação Zero-Placebo**: `ScriptCore.TaskStateCollection` (`ScriptCore\TaskStateCollection.cs`) **NÃO** participa do loop de simulação por tick (só roda em Save/Load e formatação de stack trace). Descartado como alvo de otimização de stutter.

---

## 2. Subsistema B — `Autonomy`, `SimUpdate` & `Queries.GetObjects`

| ID | Gravidade | Localização Exata | Causa Raiz Comprovada |
|---|---|---|---|
| **B-01** | **CRÍTICO** | `SimUpdate.cs:39, 146, 150–153, 281–318` (`SimUpdate.Simulate`) | **Bug de Spin-Loop LowLOD**: `uint num3 = 0u` só recebe `kSimUpdateSleepTicks` quando `IsRunningHighLODSimulation && sUpdateLimit < 2`. Todos os **100+ NPCs LowLOD** e HighLOD excedentes caem em `Simulator.Sleep(0u)` (linha `317`), acordando **todos os ticks (30 Hz)** inutilmente! |
| **B-02** | **CRÍTICO** | `Autonomy.cs:1902–1907`; `SeasonsManager.cs:4358–4386` | **Bomba de GC em Chuva/Granizo**: Durante chuva/granizo, para **cada IOP externo** avaliado na autonomia, chama `iop.InteractionDefinition.CreateInstance(...)` (alocando instância completa + `ConfigureInteraction()`) apenas para passar em `IsShelteredFromPrecipitation`, que **ignora `ii` em 99,9% dos objetos** (só usa se `target is ICanCountAsBeingIndoors`)! |
| **B-03** | **CRÍTICO** | `ActionData.cs:397–404`; `ActionAvailabilityData.cs:139–162`; `SocialComponent.cs:1866–1914`; `Conversation.cs:807–815` | `ActionData.Test()` executa `Delegate.CreateDelegate(...)` **sem cache** a cada chamada; `ActionAvailabilityData.GetInternal` roda reflexão + `Localization.LocalizeGenderString` + `string[]` para pie menu **mesmo com `isAutonomous == true`**, depois descarta o menu e executa `ActionData.Test()` **2× a 3×** sobre a mesma interação. |
| **B-04** | **CRÍTICO** | `GameObject.cs:1941, 2235–2248`; `InteractionDefinitionUtilities.cs:380, 614–630`; `InteractionScorer.cs:334` | **Tempestade de P/Invoke por IOP**: Cada candidato na autonomia cruza a ponte C#↔C++ **6 a 10+ vezes** (`Slots.GetParentId` 3×, `World.IsOnRoof`, `Objects.GetPosition` + `World.IsPositionOutside` 2×, `GetDistanceToObject`) = **10.000–50.000 P/Invokes por única rodada de autonomia** em lotes densos, **sem nenhum yield** em `ScoreInteractionsForLocalAutonomy` (`Autonomy.cs:2148`). |
| **B-05** | **ALTO** | `SimDescription.cs:6277–6313` (`Find`); `Household.cs:1907–1917` (`Find`); `Autonomy.cs:1882` | **Zero índice hash**: `SimDescription.Find(ulong)` varre linearmente todas as famílias (`O(N_town)`) e, em caso de miss (morto/turista/ID antigo), dispara **`Queries.GetObjects<Urnstone>()`** (P/Invoke global + array no mundo inteiro) — chamado **por IOP** dentro de `Autonomy.CalculateScoreForObjectInteraction`! |
| **B-06** | **ALTO** | `Lot.cs:4290–4326` (`GetObjectsInRoom<T>`); `SimUpdate.cs:444–547` (`CalculateSimEnvironmentScore`) | Apenas `IPortalConnectionObject` usa `CacheRoomObjects<T>()` (`Lot.cs:4031`). Para `GameObject` e `IAromainator`, `GetObjectsInRoom<T>` puxa **todo o lote** (`Queries.GetObjects<T>(lot)`) a cada 2 sim-minutos por Sim HighLOD interno e ainda chama `GetObjectsInRoom<IAromainator>.Count` mesmo quando `GetObjects<IAromainator>().Length == 0`! |
| **B-07** | **ALTO** | `LotManager.cs:377–391` (`AllLotsWithoutCommonExceptions`); `UnchartedIslandMarker.cs:495–521` | Aloca `new List<Lot>()` e dispara `lot.CountObjects<UnchartedIslandMarker>()` (P/Invoke) para **todos os lotes do mundo** em toda leitura da propriedade, mesmo em mundos sem ilhas inexploradas. |
| **B-08** | **ALTO** | `Autonomy.cs:76, 1749–1785, 2165, 2701`; `Lot.cs:4379–4391`; `InteractionScorer.cs:275–316` | (1) Traço **Loner** chama `lot.GetAllActors()` (aloca `new List<Sim>`) em **cada IOP** para contar Sims no mesmo cômodo (invariante do ator!); (2) `DaycareSituation`, `Party`, `Relationship.GetBFF*` e `DesireCurve.GetDYFromDX` recalculados milhares de vezes por rodada sendo invariantes; (3) `InteractionCheckTable` tem apenas **109 buckets** (`Autonomy.cs:76`), degradando para busca linear em lotes com 3.000+ IOPs; (4) `Autonomy.cs:2165` chama `lot.GetObjects<Sim>()` (P/Invoke) quando `Lot` já mantém `mSims`/`mAnimals` em C#. |

---

## 3. Subsistema C — Routing & Cascatas de *Isla Paradiso* / *Bridgeport*

| ID | Gravidade | Localização Exata | Causa Raiz Comprovada |
|---|---|---|---|
| **C-01** | **CRÍTICO** | `SimRoutingComponent.cs:1322–1475` (`DoRouteFailureBehavior`); `Core\GoHome.cs:289–369`; `Autonomy.cs:1141–1145`; `Sim.cs:48193`; `InteractionQueue.cs:565–572` | **Tempestade Infinita de `GoHome` (15–50 planos A\* por falha)**: (1) `DoRouteFailureBehavior` executa 1–3 planos C++ extras + caminhada para NPCs fora da câmera antes de checar LOD na linha `1474`; (2) `Autonomy.RunAutonomy` chama `MakeSimGoHome` com `isAutonomous: false`, fazendo `InteractionQueue` chamar `Target.ClearBlockTime()` (zerando o cooldown da casa); (3) `GoHome.Run()` executa **15–17 planos C++ síncronos** (30–50 com casa-barco/metrô) em loop infinito porque `RunStuckCheckHelper` (`LotManager.cs:98–151`) só roda 1×/dia às 03:00 e aborta se o Sim mexer 1 mm! |
| **C-02** | **CRÍTICO** | `Sims3GameplayObjects\...\Helm.cs:543–549`; `Houseboat.cs:1612–1652, 2168–2210`; `Gangway.cs:213–230` | **Bug Raiz de *Isla Paradiso***: `Houseboat.NpcMovePortCallback` dispara migração autônoma de casas-barco (15%/dia; **100%** se `StationaryAtSea`). `Helm.MoveToPort.Run()` chama `houseboat.LeavePort(Actor)` **sem checar o retorno booleano** e executa `houseboat.SetPortGangway(gangway)` mesmo se `LeavePort` falhar — deixando a casa-barco fisicamente no Porto A com a passarela apontando para o Porto B do outro lado do oceano! |
| **C-03** | **CRÍTICO** | `SimRoutingComponent.cs:2210–2340` (`CheckAndUpdateRouteForStations`); `CommonDoor.cs:1374–1426` (`GetRouteThroughDoor`) | **Multiplicador 9×–12× de *Bridgeport***: `CheckAndUpdateRouteForStations` executa `Queries.GetObjects<IStation>()` em toda rota entre lotes e realiza até **4 planos C++** (sobrescrevendo `r` e tendo que replanejar o caminho original quando rejeita o metrô!). `CommonDoor.GetRouteThroughDoor` (usado na entrada de todo prédio) planeja **3 rotas consecutivas** (frente + trás + radial), resultando em **9–12 planos A\* síncronos** para atravessar 1 lobby. |
| **C-04** | **CRÍTICO** | `ElevatorInterior.cs:59, 334–361, 440–443, 1040–1055`; `ElevatorDoors.cs:58–128, 215`; `PortalComponent.cs:104–220` | **Deadlock & Spin-Wait dos Elevadores (*Bridgeport*)**: (1) `OnPortalStart` roda `while (!mbElevatorReadyForLaunch) Simulator.Sleep(0u)` **todo frame**; (2) `mFailsafeTime` é campo compartilhado do componente — cada novo Sim entrando reseta o timeout de 30 min de quem já está preso; (3) *Race condition* de 1 tick em `mbElevatorReadyForLaunch = true; Sleep(0u); false`; (4) `IsElevatorFull()` retorna `false` hardcoded; (5) Trava global de toda a coluna + `DynamicSimFootprint` de Sims esperando trava quem está saindo, enquanto `AcquireLaneRouteAction` remove e re-insere na fila a cada `0.25` sim-min! |
| **C-05** | **ALTO** | `ObstacleEncounteredRouteInterruptAction.cs:176–371`; `RoutingComponent.cs:473–488, 1585–1596`; `GetInBoatRouteAction.cs:40–181` | (1) `ObstacleEncounteredRouteInterruptAction` fixa `mnCheckFrequency = 1` (`:303–304`), ignorando o tuning `2..3`, replanejando em **todo ciclo de animação por 50 sim-min** (e early returns vazam `RouteOption.BlockedByPeople = true`); (2) `GetInBoatRouteAction` + `Boat.GetOut*` forçam `ContinueAndPopPathAndReplan` em cada transição água/terra (até `kMaxWaterEntries = 10` antes de reset); (3) `RoutingComponent.PushSimsStatic` (`:1585–1596`) possui bug de duplo `i++` pulando metade dos Sims empurrados. |
| **C-06** | **MÉDIO-ALTO** | `Terrain.cs:11636–11710` (`PreModifyRouteForSpecies`, `CanTurnInPlace`); `SimIFace\Route.cs:991–1002` (`PlanToLotCore`) | (1) `ShouldSkipTurnJigChecks` retorna `false` para `SittingInBoat`, instanciando e destruindo um **`GuitarJig`** no mundo em todo `Plan`/`Replan` de barco num lote (mesmo `ModifyRouteForSpecies` abortando se `boat != null`!); (2) `PlanToLotCore` dispara `AboutToPlanCallback` **duas vezes** por chamada. |

---

## 4. Plano Cirúrgico do Profiler "Zero Placebo" (Fase 1)

Antes de ativar qualquer patch de otimização, o `Core Bridge` instrumentará estes **12 pontos P0** via **In-Memory IL-Patcher** + timer QPC nativo (`InternalCall`), gravando relatórios `.csv`/`.json` e enviando snapshots ao `Companion64`:

| Grupo | Pontos de Instrumentação P0 | Métricas Coletadas |
|---|---|---|
| **Engine Nativa (C++)** | Frame-time loop, `VirtualQuery` (32-bit VA), `Simulator_GetUsedBytesImpl` (`0x0076CD00`), `CreateFileW`/`ReadFile` | Frame-time P50/P95/P99/1% Low (ms), VA usado + maior bloco contíguo (MB), delta de bytes Mono/seg, I/O ms |
| **Tick & Alarmes** | `AlarmManager.Simulate` (`:543`), `LotManager.CleanUpLotsAndInventories` (`:600`), `EventTracker.ProcessEvent` (`:77`) | ms/call, spike máximo, top callbacks `> 1 ms`, eventos sem listener, tamanho máximo do bucket wildcard (`Key==0`) |
| **GC Churn 30 Hz / 6 Hz** | `Motives.UpdateMotiveLerp` (`:618`), `Lot.UpdateReactions` (`:8425`), `ReactionBroadcaster.PulseSims` (`:271`), `Autonomy.Update` (`:990`) | Calls/sec, ms inclusivo, delta `GetUsedBytes()`/sec |
| **Autonomy & Queries** | `SimUpdate.Simulate` (`:123`), `SimUpdate.CalculateSimEnvironmentScore` (`:414`), `Autonomy.ScoreInteractionsForLocalAutonomy` (`:2148`), `ActionData.Test` (`:282`), `ScriptCore.Queries.Query_GetObjects*` (`ScriptCore\Queries.cs:44–92`) | Wake-ups LowLOD vs HighLOD, IOPs testados, hits de chuva `CreateInstance`, histograma de `Queries.GetObjects` por `Type`, miss-rate de `SimDescription.Find` |
| **Routing & Cascades** | `ScriptCore.Route.Plan*/Replan*` (`:900–1010`), `CheckAndUpdateForHouseboats` (`:2342`), `CheckAndUpdateRouteForStations` (`:2210`), `DoRouteFailureBehavior` (`:1322`), `GoHome.Run` (`:261`), `ElevatorPortalComponent.OnPortalStart` (`:305`) | Tempo exclusivo C++ A\* vs callback C#, contagem de planos recursivos, planos desperdiçados off-camera, frames em spin-wait de elevador, top lotes/Sims falhando rota |

---

## 5. Matriz Ranqueada de Otimizações da Fase 3 (`SimFluidity`)

### Tier 1 — Cirurgias de C# via In-Memory IL-Patcher *(ROI Imediato, Risco Baixo, 100% Compatível com NRaas/ErrorTrap)*

1. **Correção do Spin-Loop LowLOD em `SimUpdate.Simulate`** (`SimUpdate.cs:146, 281–318`) — atribuir `num3 = 15u..30u` para LowLOD e excedentes do limite de 2 HighLOD/tick.
2. **Zero-Alloc nos Loops de 30 Hz & 6 Hz**:
   - `Motives.UpdateMotiveLerp` (`Motives.cs:620`) → lookup direto nos 11 `CommodityKind` sem `new List<Motive>()`.
   - `OpportunityManager.UpdateOpportunities` + `OpportunityHistory` → early-exit se count == 0 + listas lazy.
   - `BuffManager` / `SkillManager` / `MapTagManager` → iterar `mValues.Values` direto (sem boxing de `GenericManager.List`) + listas lazy.
   - `Lot.UpdateReactions` & `ReactionBroadcaster` → buffers reutilizáveis + bitmask de espécie + cache de `LotDetailPriority`.
   - `Autonomy.cs:1902` (Chuva/Granizo) → só chamar `CreateInstance` se `target is ICanCountAsBeingIndoors`.
3. **Alívio dos Freezes de Alarme (00:00 / 03:00)**:
   - *Frame-Time Budgeting* (`2–3 ms/tick`) em `AlarmManager.Simulate()` (`AlarmManager.cs:543`).
   - Fatiamento com `Simulator.Sleep(0u)` em `LotManager.CleanUpLotsAndInventories` (a cada 2–4 lotes / 10 Sims) e `Relationship.DecayAll`.
4. **Otimização de Autonomy, Social & Queries em C#**:
   - Cache de `Delegate` em `ActionData.Test` e `Conversation.IsSuitable`; pular `GetParentMenu`/localização e testes duplicados quando `isAutonomous == true`.
   - Índice `Dictionary<ulong, SimDescription>` e `Dictionary<ulong, Household>` O(1) para `SimDescription.Find` / `Household.Find` (eliminando varredura global de `Urnstone`).
   - Correção de `Lot.GetObjectsInRoom<T>` + short-circuit de `IAromainator` em `CalculateSimEnvironmentScore`.
   - Cache de invariantes do ator em `Autonomy.CacheValuesToOptimizeTestFunctions` (Loner, Party, Daycare, Snub, `DesireCurve`), aumento de `InteractionCheckTable` (`109` → `1021`), cache de `UnchartedIslandMarker` em `AllLotsWithoutCommonExceptions` e `YieldIfPossible` em `ScoreInteractionsForLocalAutonomy`.
   - Correção do leak em `EventListener.Key` (cachear `mCachedKey`) + fast-path em `EventTracker.SendEvent`.
5. **Blindagem de Routing (*Isla Paradiso*, *Bridgeport* e Global)**:
   - **Off-Camera Circuit-Breaker & Backoff**: early-return em `DoRouteFailureBehavior` para NPCs off-camera; impedir `Autonomy -> MakeSimGoHome` de limpar `BlockTime`; fallback seguro após `N` falhas consecutivas de `GoHome`.
   - **Negative Path Cache** (invalidado em Build/Buy, mudança de porta/casa-barco) barrando replanejamentos topológicos impossíveis em O(1).
   - **Fix *Isla Paradiso***: checar retorno de `LeavePort` em `Helm.MoveToPort.Run` (`Helm.cs:543–549`) + opção de desativar migração autônoma de casas-barco NPC + pular `GuitarJig` para `SittingInBoat` (`Terrain.cs:11642`) + reduzir `kMaxWaterEntries` para NPCs off-camera.
   - **Fix *Bridgeport***: cachear `IStation[]` e evitar sobrescrever rota original em `CheckAndUpdateRouteForStations`; testar lado da porta antes de planejar em `CommonDoor.GetRouteThroughDoor` (3× → 1×); corrigir elevadores (`mFailsafeTime` local, `Sleep(5u)` no lugar de `0u`, generation counter no launch, capacidade real em `IsElevatorFull`, cache de coluna de elevador e fim do thrash de `AcquireLaneRouteAction`).
   - **Fixes Pontuais**: respeitar `kAvoidanceReplanCheckFrequency` + `finally` em `ObstacleEncounteredRouteInterruptAction`; remover duplo `i++` em `PushSimsStatic`.

### Tier 2 — Aceleração Nativa via `Core Bridge` C++ Multi-Thread *(Para Mundos Extremos 150+ Sims / Megalotes)*

1. **`Bridge_QuerySimsInRadius` / `Bridge_QueryObjectsInRadius` (Spatial Hash Grid 2D em C++)**: substitui varreduras nativas + alocações `T[]` de `ReactionBroadcaster`, `CalculateSimEnvironmentScore` outdoor, portas e `PushSims` por lookup O(1) em grid 8m×8m preenchendo buffer `ulong[]` pré-alocado (zero GC).
2. **`Bridge_FetchObjectSpatialBatch` (Snapshot SoA em lote)**: substitui 10.000–50.000 P/Invokes por rodada de autonomia por **1 único `InternalCall`** devolvendo arrays contíguos `(posX, posY, posZ, parentId, flags)` de todos os objetos do lote ativo + distância SIMD.
3. **`Bridge_BatchScoreTradeoffs` (Pré-Scoring SIMD condicional ao Profiler)**: caso o Profiler da Fase 1 prove que a matemática de `DesireCurve`/`Tradeoff` ultrapassa 20% do tempo de autonomia, pré-pontuar e podar candidatos inviáveis em C++ AVX2 antes de disparar `InteractionDefinition.Test` em C#.
