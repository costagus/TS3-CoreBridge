# SimFluidity v1.0 | Auditoria e ajustes da revisão 5

**Decisão de entrega.** O [manifesto](../src/CoreBridge.Patcher/corebridge_patches.json) mantém o profiler ligado, os 24 probes, `schemaVersion=1`, `simFluidityRevision=5`, `lowLodSleepTicks=0` e todas as otimizações booleanas em `false`. A revisão remove o orçamento de autonomia do modelo, do emissor de IL, da validação e do JSON. O Teste E indicou +120% de CPU em `Autonomy.Update`. A lógica de admissão e restauração de `mLastTime` continua integralmente com a EA.

## Evidência e limites

O usuário informou os resultados abaixo para o Teste F contra Vanilla Pesado, no mesmo `baseline_isla_A` congelado, três minutos em Speed 3. A pasta `reports/` disponível contém exportações até E. Os números de F descrevem o conjunto anterior de onze opções. Eles não medem o efeito isolado de cada opção nem o resultado da revisão 5.

| Medida | Vanilla Pesado | F | Variação informada |
|---|---:|---:|---:|
| Tempo médio de frame | 59,95 ms | 53,32 ms | −11,1% |
| P95 | 112,77 ms | 100,58 ms | −10,8% |
| 1% Low global | 1.689 ms | 1.135 ms | −32,8% |
| 1% Low móvel | 5.531 ms | 696 ms | −87,4% |
| Routing por 10 mil ticks | 44,31 s | 20,90 s | −52,8% |

Os probes cronometram tempo de parede inclusivo. Podem incluir espera cooperativa, callbacks, outras tarefas e planos aninhados. O total de 23,69 s do probe 19 em 128 entradas é bruto. O total de routing acima foi normalizado por ticks. Não somar essas grandezas nem interpretar a média de 185,1 ms como tempo exclusivo no planejador nativo.

As referências de gameplay abaixo partem de [Sims3GameplaySystems/Sims3/Gameplay](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/). As outras raízes são [ScriptCore](../decompiled/cs/ScriptCore/ScriptCore/) e [SimIFace](../decompiled/cs/SimIFace/Sims3/SimIFace/). Foram revistos o [dossiê](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md) e os planos [Tier 1](04_SIMFLUIDITY_TIER1_PLAN.md), [2](05_SIMFLUIDITY_WAVE2_PLAN.md), [3](06_SIMFLUIDITY_WAVE3_PLAN.md) e [4](07_SIMFLUIDITY_WAVE4_PLAN.md).

## Probe 23 | GoHome.Run

**O salto suspeito é válido.** Reproduzi a revisão 4 com o disjuntor ligado sobre a imagem extraída. O primeiro QPC escreve `V_12` em `IL_0014`, antes do `try` em `0017`. O salto em `029f` e a terceira tentativa em `034e` chegam a `0371`, dentro do mesmo `try`, para testar `ExitReason`. As oito saídas normais armazenam o booleano em `V_22` e usam `leave 04bd`. O `finally` externo começa em `03f8`. O outro `leave` pertence ao enumerador dos seguidores. Nenhum desses caminhos normais pula o início da medição. Ver [GoHome.cs, linhas 261–370](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/GoHome.cs#L261).

**Falha reproduzível no contrato do profiler.** A revisão 4 só testava o indicador de profiler ligado. Um início zero com esse indicador ligado transforma a diferença no QPC absoluto. Um início de outra sessão também pode gerar uma diferença positiva enorme. O Companion usa `Math.Max(0, fim - início)` em [TelemetryAggregator.cs](../src/Companion64/Telemetry/TelemetryAggregator.cs#L437). Essa operação aceita ambos os casos. [TaskStateCollection.cs, linhas 64–101, 128–210 e 273–408](../decompiled/cs/ScriptCore/ScriptCore/TaskStateCollection.cs#L64) mostra como o jogo salva e restaura quadros de tarefas, offsets, campos e pilha, conferindo checksums. `GoHome.Run` pode esperar carpool e rotas. Retomar uma tarefa suspensa é uma hipótese plausível. Sem os pares de QPC originais e a sequência de carga de F, não é possível determinar a origem histórica dos **378.886.859 ms**.

**Correção.** [MethodInstrumenter](../src/CoreBridge.Patcher/MethodInstrumenter.cs) usa o local de habilitação do probe 23 como marca de sessão de 64 bits. O primeiro início habilitado inicializa uma marca estática transitória. `SimRoutingComponent.SimStartup/SimShutdown` a zeram. Com o profiler desligado, `InitLocals` mantém a marca local em zero. A saída exige marca local não nula e igual à atual, início positivo, início pelo menos igual à marca e fim maior ou igual ao início. Qualquer falha vai a `endfinally` antes de ler objetos ou emitir **ambos** os pacotes. A duração legítima não tem teto. O resultado do jogo e a propagação de exceções seguem o fluxo original.

O probe agora lê o campo tipado de destino usado por `Run`, evitando `InteractionInstance.Target` que acessa o par de interação após possível descarte (`Interactions/InteractionInstance.cs`, 213–221, 321 e 2773–2785). A telemetria de Sim usa `InternalLotCurrent` e `GetCachedHighLODValue`. Para Sim, `GameObject.LotCurrent` devolve o mesmo campo, mas consulta o pai. O getter de LOD anterior podia recalcular e chamar `OnAutonomyLODChanged`. A etiqueta representa o último LOD conhecido (`Abstracts/GameObject.cs`, 2002–2019 e `Autonomy/Autonomy.cs`, 472–536, 1061–1068).

[AssemblyPatcher](../src/CoreBridge.Patcher/AssemblyPatcher.cs) reabre o buffer gravado inclusive em OFF com o probe 23. Confere os relógios, os desvios de rejeição, as duas emissões, os limites do `finally`, o armazenamento do resultado e o retorno único. Em ON, [SimFluidityPatches](../src/CoreBridge.Patcher/SimFluidityPatches.cs) exige também o destino comum do disjuntor e da terceira falha. Os offsets abaixo servem apenas para reproduzir a inspeção.

| Revisão 5 | `try` externo | `finally` externo | Evento / amostra | Epílogo / retorno |
|---|---|---|---|---|
| OFF | 0024–03d7 | 03d7–04ca | 04b5 / 04c4 | 04ca / 04cc |
| ON | 0024–03f8 | 03f8–04eb | 04d6 / 04e5 | 04eb / 04ed |

## Revisão das onze opções de F

Os atalhos de NPC usam um predicado comum. Exigem Sim, seleção disponível, proxy, descrição e vínculo de volta em `CreatedSim`. Excluem ativo, selecionável, cavaleiro, montaria e líder de `GoHome` com lista de seguidores. Sem esses dados, preservam o caminho da EA. `Sim.HasBeenDestroyed` acessa a descrição diretamente e depois consulta o proxy nativo. A guarda usa o vínculo e o proxy já disponíveis. Ver `Actors/Sim.cs` 46156, 46457–46497, 46597, 46618 e 47112–47114, `CAS/SimDescription.cs` 1886, `Abstracts/ScriptObject.cs` 14–28 e `ActorSystems/InteractionQueue.cs` 1264–1271.

| Opção | Evidência no decompilado e decisão |
|---|---|
| `lowLodSleepTicks` | `Actors/SimUpdate.cs` 139–153 e 281–318. Mantém a decisão original do LOD, a quota excedida, o timer e o laço do ativo. Só altera o segundo sono com atraso zero, NPC elegível LowLOD fora de rota. F usou 15. |
| `lowLodSleepJitter` | Mesmo local. Mistura GUID e tick já lido, sem RNG da simulação. Com base 15 gera 15–25. Limita o resto perto de `uint.MaxValue`. Ligada sozinha usa base 15. A média do atraso aumenta. |
| `motiveLerp` | `Autonomy/Motives.cs` 516–529, 618–640 e 727–744, `Motive.cs` 623–640 e 834–851. Carrega o dicionário uma vez, ignora tabela/item nulo, mantém as 11 chaves distintas e a aritmética singular. Nenhum `newobj`, `newarr` ou `box` no corpo. A chave deve seguir a commodity, como na criação EA. |
| `rainHail` | `Autonomy/Autonomy.cs` 1733 e 1902–1918, `Seasons/SeasonsManager.cs` 4353–4374, `Interactions/InteractionDefinition.cs` 357–364 e 382, `InteractionInstance.cs` 533–561 e 2116. Mantém as nove definições seladas da lista auditada, cast do alvo, abrigo especial, inventário e incremento de ID. Só verifica o NPC após casar definição e alvo. Outros tipos e jogadores continuam na fábrica. |
| `offCameraRouteFailSkip` | `Actors/SimRoutingComponent.cs` 1322–1475 e 1562–1569. Preserva filtros de animação, autonomia, LOD, visibilidade imediata e contexto que aceita yield. Espera 60 ticks. A falha continua visível ao executor, mas o NPC pode ficar em posição diferente. |
| `houseboatHelmLeavePortFix` | `Objects/Island/Helm.cs` 516–554 e `Houseboat.cs` 1710–1758. O falso de `LeavePort` encerra as commodities e a interação, sem revincular a passarela. Sucesso, barco já no mar e limpeza de porto permanecem originais. Protege também o jogador de um vínculo incorreto. |
| `boatTurnJigSkip` | `Core/Terrain.cs` 11636–11725. O retorno incondicional para `SittingInBoat` foi restrito ao NPC elegível. Para ele permanece a diferença em `IgnorePrivateFootprints` e no teste de giro. O jogador conserva o teste terrestre original. |
| `lotReactionsIdleSkip` | `Core/Lot.cs` 8310–8354 e 8425–8458, `Autonomy/ReactionBroadcaster.cs` 225–260, 271–449 e 619–646. Zero não chama o processamento completo, um usa referência local, vários mantêm cópia. Após atualizar o raio, a guarda tolera descarte que anulou `SimsAlreadyConsidered`. Mantém pulsos parciais, expiração, saídas e limpeza. |
| `routeStormBackoff` | `SimRoutingComponent.cs` 1322 e 1562, `SimIFace/Simulator.cs` 263–311 e 452. Sucesso limpa a série. Três falhas da mesma chave, intervalo até 900 ticks, permitem sono de 300 sem acumular os 60. Lote mundial exige ponto igual. Validação compartilhada calcula o comprimento quadrático uma vez e descarta origem, NaN, infinito e `OutOfWorld`. |
| `alarmFrameBudget` | `Utilities/AlarmManager.cs` 18–34 e 543–614, `Core/Lot.cs` 8310–8354. Saldo QPC/64 por tick, até três adiamentos. Uma chamada retomada não debita um saldo já renovado por outro gerente. Com saldo esgotado, a cabeça com dono Sim protegido, descrição correspondente ou callback vinculado diretamente ao Sim passa. Callback nulo segue para limpeza. Mantém ordem, repetição e exceções. |
| `routePlanStormBreaker` | `ScriptCore/Route.cs` 77–93, 812–870, 883–1010 e 1332. Duas áreas por GUID, raio 8, três falhas em até 900 ticks e suspensão de 300. A consulta sem histórico sai antes de testar postura e destino. Par de callbacks v5 ausente, incompleto ou inválido mantém o planner. O resultado é registrado após os reparos. O atalho de retorno para casa continua após o teste de cancelamento. |

**Limites de proteção.** As guardas verificam o estado na decisão. Uma troca de seleção durante um sono já iniciado não o interrompe. Alarmes globais, closures e itens atrás de uma cabeça adiada podem ter efeitos indiretos no jogador. O orçamento é flexível e não interrompe callbacks. O disjuntor herdado pode agrupar pontos próximos com opções diferentes. Esses limites precisam de ensaio ao vivo.

## Três opções novas, independentes e desligadas

As três exigem revisão 5 e alteram somente GameplaySystems. As reduções abaixo são contagens de operações nos caminhos indicados. A frequência desses caminhos em F e o ganho de tempo ainda não foram medidos. Os cortes de trabalho redundante valem também para HighLOD e selecionáveis porque mantêm o resultado dos testes, os callbacks e os deltas. Não introduzem uma nova política de espera.

### `routeCallbackFollowerReuse` | Menos consultas por plano

[ScriptCore/Route.cs, linhas 984–1010](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L984) chama `Route_ReplanFromPosition` entre os callbacks de plano e, no sucesso, consulta o início do caminho. O parâmetro `fromPt` é passado ao nativo e registrado como início na falha. Ele **não integra a chave do disjuntor**. O probe 19 inclui os callbacks, inclusive os novos planos feitos dentro deles. As 128 entradas, média de 185,1 ms e pico de 908 ms não separam tempo nativo, sucesso, falha, aborto nem origem da chamada.

* O controle de repetição só alcança falhas recorrentes do mesmo Sim elegível com destino aproximado válido. Sucessos limpam a área. `Route.ShallowCopy` e a criação por handle podem deixar `mDestinationPoint` na origem (`ScriptCore/Route.cs` 39, 487–523, 750–767, 812–870). Barcos como seguidores e reparos com estado de passarela ativo passam. Nem todo replan de casa-barco está nesse estado. `FixupGangwayRoutePlan` também pode limpá-lo.
* [SimRoutingComponent.cs](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L2184) 2184–2208 e 2304–2338 testam estações e podem restaurar a origem. Em 2342–2425 e 2475–2699, passarela, escada e barco mudam opções, ignoram objetos, inserem subcaminhos e replanejam. `ObjectComponents/RoutingComponent.cs` 540–581 continua após retirar um caminho. `Routing/PathAdaptor.cs` 102–139 pode encerrar a ação por falha. Cachear só destino/origem ou abortar essas chamadas poderia impedir recuperação e desembarque. Não aumentei o raio ou o prazo.
* Corte comprovado em `SimRoutingComponent.cs` 1996–2004 e 2184–2191. Para um proxy presente, as sequências iniciais dos dois callbacks liam `Follower` quatro e três vezes. [Route.Follower](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L77) chama `Simulator.GetProxy`, que chega a [Simulator_GetTaskImpl](../decompiled/cs/ScriptCore/ScriptCore/Simulator.cs#L427). `ScriptProxy.Target` apenas lê `mTarget` na linha 43. Agora cada prefixo resolve o proxy e o alvo uma vez e duplica o alvo na pilha para os mesmos casts. **Até cinco consultas nativas a menos** por par completo, sem compartilhar referências entre callbacks. Proxy nulo retorna como antes. O plano, RNG, escolhas de transporte e correções permanecem.

### `emptyDelayedBuffsSkip` e `emptyOpportunitiesSkip` | Menos listas vazias

[Autonomy.cs](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Autonomy.cs#L990) 990–1032 aplica o filtro de tempo antes dos gerentes. Em 1070–1082, `RunAutonomy` chama `Update` para LowLOD antes de pontuar. HighLOD também chega pelo `SimUpdate.cs` 226. Os 21,32 s por 10 mil ticks, média de 39,3 ms e máximo de 1,02 s do probe 7 não discriminam esses caminhos.

| Caminho examinado | Decisão |
|---|---|
| [BuffManager.cs, linhas 1563–1629](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/ActorSystems/BuffManager.cs#L1563) | `emptyDelayedBuffsSkip` testa o campo público `ListSorted<T>.Count`, mantido por `Add`, `RemoveAt` e `Clear` em `Utilities/ListSorted.cs` 9–75. Zero evita a construção de uma lista e sua enumeração. Salta de `000b` a `0099`, após o primeiro `finally`. Continua em `mBuffCountList`, preserva os timeouts, buffs ativos e prioridades. Com itens, mantém cópia e remoções. |
| [OpportunityManager.cs, linhas 2911–3032](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Opportunities/OpportunityManager.cs#L2911) | `emptyOpportunitiesSkip` verifica pendências de viagem e `GenericManager.Count` (`Utilities/GenericManager.cs` 12–16). Com ambas vazias, pula sete listas e a enumeração, indo de `0017` a `0441`. Os dois indicadores já estão falsos. A chamada ao histórico continua. Com pendência, `OnTargetDeleted` pode mudar o conjunto, portanto segue tudo original. |
| `Opportunities/OpportunityHistory.cs` 431–446 | A mesma flag evita a oitava lista apenas quando o dicionário de rejeições está vazio. Em `000b` desvia para `00ad`. Rejeições existentes continuam expirando mesmo quando não há oportunidades ativas. |
| `Autonomy/Motives.cs` 642–665 | Preservar a cópia de `UpdateMotives`. Há atualizações individuais, `Sleep(0)`, teste de destruição e `MotiveChanged`. Enumerar o dicionário vivo através do yield pode invalidar a iteração. |
| `ActorSystems/MoodManager.cs` 496 em diante, `Skills/SkillManager.cs` 887–893, `Careers/CareerManager.cs` 608–618 e `Socializing/SocialComponent.cs` 2818–2845 | Preservar humor, felicidade vitalícia, progressão das habilidades, trabalho, escola, remoção de alvos destruídos e deltas sociais. A enumeração por interface em habilidades é candidata a boxing, sem evidência de impacto suficiente para trocar o enumerador nesta revisão. |
| `MapTags/MapTagManager.cs` 849–895 e `Autonomy.cs` 1016–1030 | O gerente atualiza tags especiais e a UI mesmo se a coleção principal estiver vazia. Balões já consultam `NeedsToUpdate`. Manter heartbeat, sincronização de sonhos e atualização condicional. |

## Queries e eventos descartados

* **Queries.GetObjects**, 7,6 s no recorte informado. [ScriptCore/Queries.cs](../decompiled/cs/ScriptCore/ScriptCore/Queries.cs#L44) 44–92 apenas encaminha as consultas. `Core/Lot.cs` 4163–4166 e 4290–4326 considera cache, portais e objetos que ligam cômodos. `Core/WorldLot.cs` 29–42 usa a consulta global e filtra Sims. Sem invalidação demonstrada, compartilhar arrays ou trocar o filtro muda a semântica. Em `Actors/SimUpdate.cs` 541–548, um primeiro vetor de `IAromainator` vazio torna desnecessário calcular quantos itens adicionar. O probe 9 agregado não demonstra alta frequência ou impacto desse caso. Sem patch.
* **EventTracker.ProcessEvent**, 4,09 s em 15.950 chamadas. [EventTracker.cs](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/EventSystem/EventTracker.cs#L44) 44–174 e 207–222 mantém buckets específicos e wildcard, remoções e adições durante reentrância. Mesmo sem listeners, pode drenar sonhos, disparar eventos de vida e executar o harness de desafios. Suprimir `SendEvent` ou interromper a distribuição por ausência de bucket perderia esses efeitos. Sem patch.

## Integridade, save e validação

As imagens originais reconhecidas por SHA-256 continuam restritas às duas versões abaixo. A revisão e as flags entram na chave de cache por meio dos bytes do manifesto. Usar sempre o manifesto novo com o patcher correspondente. A chave compartilhada do par de callbacks passou a `CoreBridge.SimFluidity.v5.Plan`. Uma metade ausente não deve bloquear planos. Os originais são lidos de `extracted/dlls`.

| DLL | SHA-256 |
|---|---|
| GameplaySystems | `1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5` |
| ScriptCore | `D819DF03E3E6D28C5C79334F7A69D92CEF80FE6A98411D1F98F21B6169677F68` |

Em ON, os 15 campos injetados em GameplaySystems têm `Persistable(false)` confirmado na saída. São 11 no componente de rota, três em alarmes e a marca do probe no stub. Em OFF há apenas a marca. Nenhum campo novo em ScriptCore. [PersistedClass.cs, linhas 673–690](../decompiled/cs/ScriptCore/ScriptCore/PersistedClass.cs#L673) exclui campos assim marcados. Nenhuma edição do serializador, migração ou escrita em saves. O jogo também valida o checksum dos métodos de tarefas suspensas. Alterações de IL entre versões podem invalidar uma tarefa salva. A exclusão dos campos não demonstra que todo quadro suspenso será retomado após alternar versões.

Build com `dotnet build src/CoreBridge.Patcher -c Release --no-incremental`, **0 erros e 0 avisos**. Patcher com `--strict`, sem cache, seguido pelo binário já existente de `PatcherVerifier verify-patched`. Saídas e ensaios adicionais no diretório temporário. Conferidos os logs de aplicação das otimizações, sem fallback.

| Perfil | GameplaySystems | ScriptCore | Verificador | Pilha de avaliação verificada à parte |
|---|---:|---:|---|---|
| OFF, manifesto distribuído | 16/16 | 8/8 | 24/24, CLR 2.0 e NativeStub OK | 68 + 8 métodos |
| ON, base 15 e todas as booleanas ligadas | 16/16 | 8/8 | 24/24, CLR 2.0 e NativeStub OK | 75 + 10 métodos |

O ensaio temporário com Cecil conferiu alturas de pilha, junções, desvios, handlers e `MaxStack` nos métodos selecionados. Interpretou o `finally` gravado do probe 23 com getters de ator e destino simulados como nulos. Nos dois perfis, seis casos sem emissão cobriram desabilitado, início zero, marca apagada, marca diferente, início anterior à marca e relógio invertido. Três casos válidos emitiram exatamente um evento e uma amostra com o mesmo delta, inclusive duração zero e duração longa. Foram verificados sucesso, falha e oito saídas. As três novas flags, o orçamento de alarmes e o disjuntor também passaram individualmente no patcher de GameplaySystems com profiler. O conjunto completo foi aplicado às duas imagens sem probes.

**Validação ao vivo pendente.** Não houve execução do Mono do jogo, ErrorTrap ou Overwatch. Repetir F com a revisão 5, depois alternar cada opção nova e o conjunto no mesmo save descartável, câmera, horário e Speed 3. Comparar tempos por 10 mil ticks, frames, chamadas, alocação e progresso da simulação. Conferir retorno de NPCs, troca de seleção, portos, montarias, passageiros, alarmes simultâneos, expiração de buffs e rejeições, callbacks de viagem, reset e recarga durante `GoHome`. Repetir com e sem os mods. Só atribuir ganho após comparação pareada. Reverter uma opção desligando-a e reiniciando com o manifesto atualizado.
