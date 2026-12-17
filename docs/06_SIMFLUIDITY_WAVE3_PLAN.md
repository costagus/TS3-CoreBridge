# 06 — SimFluidity | Onda 3, controle de novas tentativas e orçamento de alarmes

**Estado** — Implementação e verificação offline para TS3 1.67.2.024037. Os intervalos de espera e o orçamento da Onda 3 são parâmetros de teste. Ainda não há benchmark ao vivo dessa revisão.

## 1. O que mudou com o Teste C

O teste informado pelo usuário durou três minutos em Speed 3, em Isla Paradiso, PID 22944. Complementa os achados C-01 e A-02 do [dossiê](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md) e substitui a decisão de retornar imediatamente na [Onda 2](05_SIMFLUIDITY_WAVE2_PLAN.md).

| Evidência fornecida | Decisão |
|---|---|
| `Lot.UpdateReactions` com −86,8% de chamadas e −22,3% de CPU. Alocação total do Mono −39,4% frente a A | Preservar a transformação anterior e manter sua configuração constante durante a comparação. |
| `DoRouteFailureBehavior` passou de cerca de 743 ms para 0,0047 ms. O NPC `0x374A0055517A5910` acumulou 60 falhas em três minutos | Restaurar espera cooperativa e aumentar o intervalo em sequências de falhas. Não usar o ID no código. |
| `routePlanFailRate` de 16,2% para 30,2%, CPU de routing C++ +25,2%, P99 de 275 para 434 ms e pior 1% em 900 ms | Medir tentativas por ator, custo total de planejamento e cauda dos tempos de frame. O menor tempo por reação mascarou mais trabalho em outras rotinas. |
| Um pico de 4,3 s em `AlarmManager.Simulate` | Limitar a drenagem entre itens. Uma única medição não separa um callback longo de vários callbacks consecutivos. |

## 2. Instalação e reversão

O [manifesto](../src/CoreBridge.Patcher/corebridge_patches.json) mantém os 24 probes e `schemaVersion=1`. A revisão passa a **3**. O manifesto distribuído deixa todas as otimizações desligadas. Para testar o novo comportamento, usar o manifesto de revisão 3 também no caminho efetivamente carregado pelo jogo.

| Flag | Padrão | Efeito independente |
|---|---|---|
| `offCameraRouteFailSkip` | `false` | Substitui a reação cara do NPC fora de vista por uma espera de 60 ticks. |
| `routeStormBackoff` | `false` | A partir da terceira falha elegível no mesmo destino, espera 300 ticks por falha. |
| `alarmFrameBudget` | `false` | Compartilha aproximadamente 15,625 ms por tick de simulação entre os gerenciadores de alarmes. |

[AssemblyPatcher](../src/CoreBridge.Patcher/AssemblyPatcher.cs) aplica [SimFluidityPatches](../src/CoreBridge.Patcher/SimFluidityPatches.cs) à imagem original antes da instrumentação. A guarda SHA-256 continua restrita à `Sims3GameplaySystems.dll` auditada na Onda 2. A chave de cache combina SHA-256 da imagem e SHA-256 dos bytes do manifesto. Os dois novos recursos e o comportamento corrigido de câmera requerem revisão 3. Um manifesto antigo pode encontrar o cache antigo antes mesmo da validação gerenciada.

Conferir no log de geração a aplicação das flags desejadas e ausência de fallback. Se uma transformação falhar na validação, o patcher tenta novamente sobre o buffer intacto só com o profiler. Para reverter, desligar a flag no manifesto de revisão 3 e reiniciar. Os novos campos usam `[Persistable(false)]`. Não há alteração de DLL original ou migração de saves.

## 3. Auditoria da rota e política de espera

### Caminho verificado

| Fonte em `decompiled/cs/` | Assinatura ou comportamento |
|---|---|
| [SimIFace/Route.cs:949](../decompiled/cs/SimIFace/Sims3/SimIFace/Route.cs#L949) | `public abstract RoutePlanResult Plan()`. `PlanToLotCore(ulong lotId)` em 991 adiciona um destino de lote antes de planejar. |
| [ScriptCore/Route.cs:900](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L900) | `public override RoutePlanResult Plan()` chama `Route_Plan` entre callbacks. `public override RoutePlanResult Replan()` em 957 chama `Route_Replan`. |
| [ScriptCore/Route.cs:812](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L812) | `public override void AddDestination(RouteDestination destination)` atualiza `mDestinationPoint`. Em 1332, `public override Vector3 GetApproximateOriginalDestination()` devolve esse ponto. |
| [Actors/SimRoutingComponent.cs:1562](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L1562) | `public override bool DoRoute(Route r)` testa `r.PlanResult.Succeeded()`. O executor auditado pertence a `SimRoutingComponent`. Uma falha de plano passa por `private void DoRouteFailureBehavior(Route r)` em 1322, adiciona `ExitReason.RouteFailed` e retorna falso. |
| [Core/GoHome.cs:289–358](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/GoHome.cs#L289) | Há planejamento e novas tentativas com `DoRouteFail=false` antes da tentativa final com reação habilitada. |
| [SimIFace/Simulator.cs:263–311](../decompiled/cs/SimIFace/Sims3/SimIFace/Simulator.cs#L263) | `public static long TicksElapsed()` e `public static bool CheckYieldingContext(bool shouldThrowException)`. O segundo retorna falso se yields estão desativados ou a tarefa é inválida, usando argumento falso. |
| [SimIFace/Simulator.cs:452](../decompiled/cs/SimIFace/Sims3/SimIFace/Simulator.cs#L452) | `public static void Sleep(uint tickCount)` verifica o contexto e chama o simulador. |

### Ordem de execução

1. **Plano aceito** — No ramo de sucesso inicial de `DoRoute`, zerar a sequência antes da execução. Conta-se falha de planejamento recebida pelo executor, inclusive quando a animação está suprimida. Falha posterior de movimento em um plano aceito não alimenta o contador.
2. **Falha e proteção do jogador** — Com `routeStormBackoff`, avaliar o histórico na entrada de `DoRouteFailureBehavior`, antes dos filtros de animação. Sim ativo ou selecionável limpa a sequência e segue o jogo original. O cache tem uma entrada por instância de `SimRoutingComponent`, com contador saturado em três, último tick, lote e ponto. Não retém referências de rotas, Sims ou lotes.
3. **Chave e validade** — Consultar [public static Lot GetLotAtPoint(Vector3 point)](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/LotManager.cs#L1542) somente com destino válido. Descartar ponto zero, não finito ou `OutOfWorld`. Em lote comum usar `LotId`. No lote mundial, lote ausente ou ID zero exigir ponto idêntico para não agrupar toda a estrada ou o mar. Mudança de chave, relógio retrocedendo ou intervalo superior a 900 ticks desde a última falha reinicia a série em um. Destinos distintos no mesmo lote comum podem compartilhar a série.
4. **Terceira falha e seguintes** — Se `Simulator.CheckYieldingContext(false)` permitir, executar `Simulator.Sleep(300u)` e retornar. Essa política também alcança NPCs visíveis não selecionáveis em sequência de falhas. Quando dispara, substitui a reação inteira e não soma os 60 ticks.
5. **Falha comum** — Preservar os filtros originais de `DoRouteFail` e frequência. Com `offCameraRouteFailSkip`, exigir Sim não ativo, não selecionável, autonomia presente, LowLOD e `World.IsObjectOnScreen(ObjectGuid)` falso. Verificar o contexto imediatamente antes de `Simulator.Sleep(60u)`. Retornar sem animar nem gerar planos auxiliares. Em contexto sem yield, manter os caminhos originais nas duas políticas.

O backoff suspende a tarefa que acabou de receber a falha. O primeiro plano já ocorreu. Não há falsificação de `PlanResult`, alteração dos callbacks nativos ou bloqueio global de `Route.Plan`. Consultas especulativas que nunca chegam a `DoRoute` e loops internos de replanejamento permanecem fora da cobertura. Os ticks não representam milissegundos fixos. A duração do probe 22 inclui o sono cooperativo e pode aumentar mesmo com redução de CPU.

## 4. Orçamento compartilhado de alarmes

[Utilities/AlarmManager.cs:543–614](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Utilities/AlarmManager.cs#L543) declara `public void Simulate()`. Cada [Lot.Simulate](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/Lot.cs#L8310) chama seu gerenciador. A unidade do orçamento é o tick de `Simulator.TicksElapsed()`, não o frame de apresentação gráfica.

1. Manter `SimClock.CurrentTime()` e a comparação estrita originais. Um timer futuro continua encerrando a passagem. Antes de alterar a fila para um registro limpo, callback nulo ou timer vencido, consultar o saldo do tick. A função gerada `CoreBridge_TryStartAlarm` inicializa o saldo em `QpcFrequency() / 64` quando muda o tick. O contador é compartilhado e não se multiplica pelo número de lotes.
2. Medir com `NativeStub.QpcNowTicks()` do CoreBridge desde a admissão até o retorno ao teste do laço. Descontar também o último item quando a fila fica vazia. Não cobrar o intervalo entre lotes. As referências QPC são emitidas mesmo com a lista de probes vazia e dependem do componente nativo carregado.
3. Sem saldo, retornar antes de remover a cabeça ou alterar `mTimers`. A próxima passagem relê a fila e o relógio. Em lote inativo com trabalho adiado, pular somente `Sleep(kInactiveLotSleepTicks)` de 30 ticks e manter o `Sleep(0u)` final. Se houver cancelamento ou reagendamento, o retorno por fila vazia ou cabeça futura limpa a indicação de adiamento.
4. Após três adiamentos consecutivos no mesmo gerenciador, permitir um item mesmo sem saldo para evitar espera indefinida. Esse mecanismo e callbacks indivisíveis tornam o limite flexível. O custo de um callback que sozinho leve 4,3 s pode continuar visível. A fila de tarefas criada por `InvokeYieldingAlarm` executa fora do orçamento de despacho.
5. Preservar os caminhos originais de remoção, reinserção dos repetitivos, tratamento de proxy destruído, execução síncrona, despacho assíncrono, captura de exceção e propagação de `ResetException`. Nenhum novo `Sleep` é emitido em `AlarmManager`. O adiamento pode alterar a ordem entre lotes e o instante de disparo. Repetições atrasadas continuam seguindo a regra do jogo de avançar até o próximo vencimento aplicável.

## 5. Verificação e Teste D

**Offline** — Build Release e execução em cópias temporárias de `ScriptCore.dll` e `Sims3GameplaySystems.dll` com `--strict`. Com as nove otimizações ligadas e com todas desligadas, o verificador da Fase 1 encontrou os 24 probes, 16 em GameplaySystems e 8 em ScriptCore. Também foram aplicadas as três flags desta revisão isoladamente e todas as otimizações sem probes. Inspeção do IL serializado confirmou os campos transitórios, os dois atrasos e as saídas pelo profiler.

Um ensaio temporário interpretou os desvios do IL sem probes, com chamadas de jogo simuladas. Cobriu troca de ator, lote e ponto mundial, sucesso, expiração, retrocesso do relógio, seleção, visibilidade, contexto sem yield, orçamento entre filas, cancelamento, repetição, despacho assíncrono, cabeça futura e progresso após três adiamentos. Não executou o Mono do jogo, o agendador real nem as exceções reais dos callbacks.

**Teste D proposto** — Manter save, câmera, clima, versões, mods e Speed 3 do Teste C. Exportar antes de trocar o PID. Usar uma janela de três minutos e também normalizar por 10 mil ticks. Repetir em pares alternados com a Onda 1 e as correções de lote, barco e porto constantes. Comparar primeiro sem os três controles, depois câmera corrigida, câmera mais controle de repetição, e finalmente o orçamento. Medir os alarmes também isoladamente em passagens equivalentes por 00h e 03h.

| Critério | Verificação |
|---|---|
| Rotas | Probes 16–20, 22 e 23, planos e falhas por ator e por tick, `routePlanFailRate`, P95/P99 e pior 1%. Conferir o NPC observado e os demais. Exigir menos tentativas e melhora de cauda além da dispersão entre repetições. |
| Jogabilidade | Testar Sim selecionado, troca de família, porta bloqueada, GoHome, porto, recuperação depois de remover o bloqueio e destino diferente. Rejeitar fila presa, reação suprimida no jogador ou perda de progresso. |
| Alarmes | Probe 1, máximo e distribuição, filas simultâneas, alarmes únicos, repetitivos, cancelados e tarefas com yield. Conferir horários, duplicações e atraso acumulado. Se persistir o pico, medir individualmente os callbacks antes de propor fatiamento. |
| Reações | Manter probes 5 e 6 e alocação positiva do Mono por tick como controles para detectar regressão da Onda 2. |
