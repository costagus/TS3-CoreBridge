# 05 — SimFluidity | Onda 2 em Isla Paradiso

**Estado** — Transformações implementadas e verificadas offline em TS3 1.67.2.024037. Todas começam desligadas. Os efeitos em Speed 3 ainda precisam de teste no jogo.

## 1. Evidência e escopo

O A/B informado pelo usuário para a Onda 1 registrou −48,6% em retomadas LowLOD, −86,7% em `Motives.UpdateMotiveLerp` e −30,8% na alocação do heap Mono por tick. Estes valores servem de referência para o próximo teste. A Onda 2 trata os itens C-01, C-02, C-06 e A-03 do [dossiê](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md) e mantém o fluxo de transformação do [plano anterior](04_SIMFLUIDITY_TIER1_PLAN.md).

| Observação em Speed 3 informada pelo usuário | Hipótese a testar |
|---|---|
| Picos de 500–835 ms em planejamento e casas-barco, dez NPCs com 15–16 falhas seguidas | Preservar a associação ao porto em falhas de saída e evitar o teste de giro terrestre em barcos pode reduzir trabalho repetido. |
| `DoRouteFailureBehavior` com média de 743 ms e máximo de 1.504 ms | NPCs fora de vista podem dispensar as rotas adicionais da reação à falha. |
| Cerca de 68 mil chamadas de `UpdateReactions` e 7 mil de `PulseSims` por 10 mil ticks | Parte das chamadas e cópias pode ser eliminada sem perder entradas, saídas ou expirações. |

Os tempos podem incluir esperas cooperativas e chamadas aninhadas. Evitar somá-los como tempo exclusivo de CPU. O número de chamadas tampouco mede bytes alocados. Nenhuma dessas observações identifica sozinha a causa das falhas dos dez NPCs.

## 2. Contrato de instalação

O [manifesto](../src/CoreBridge.Patcher/corebridge_patches.json) usa `schemaVersion=1` e `simFluidityRevision=2`. As quatro flags booleanas da tabela são independentes e têm valor inicial `false`. Para comparar com a Onda 1, manter seus três parâmetros iguais nos dois grupos. A revisão 1 continua aceita sem a Onda 2. As chaves de cache usam `SHA256(buffer original)_SHA256(bytes do manifesto)`. A revisão e cada mudança nas flags entram no segundo hash.

Os tipos abaixo pertencem a `Sims3GameplaySystems.dll`, com namespace raiz `Sims3.Gameplay`. O caminho real de Helm nesta extração corrige a referência a GameplayObjects do dossiê. O SHA-256 da imagem auditada é `1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5`. Imagens diferentes recebem aviso e seguem sem otimizações. Não ampliar a lista de hashes sem revisar os corpos e dependências.

| Flag | Tipo e fonte conferida | Declaração exata |
|---|---|---|
| `offCameraRouteFailSkip` | [Actors.SimRoutingComponent:1322](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L1322) | `private void DoRouteFailureBehavior(Route r)` |
| `houseboatHelmLeavePortFix` | [Objects.Island.Helm/MoveToPort:516](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Objects/Island/Helm.cs#L516) | `protected override bool Run()` |
| `boatTurnJigSkip` | [Core.Terrain:11636](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/Terrain.cs#L11636) | `private static bool ShouldSkipTurnJigChecks(Sim routingSim, bool preModify)` |
| `lotReactionsIdleSkip` | [Core.Lot:8310](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/Lot.cs#L8310) | `public override void Simulate()` |
| `lotReactionsIdleSkip` | [Core.Lot:8425](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/Lot.cs#L8425) | `internal void UpdateReactions(float timePassed, bool simulateFullLot)` |
| `lotReactionsIdleSkip` | [Autonomy.ReactionBroadcaster:271](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/ReactionBroadcaster.cs#L271) | `private void PulseSims(float pulseRadius, bool fullSimulation)` |

[AssemblyPatcher](../src/CoreBridge.Patcher/AssemblyPatcher.cs) chama [SimFluidityPatches.Apply](../src/CoreBridge.Patcher/SimFluidityPatches.cs) antes de criar o instrumentador. O patcher reabre a saída Cecil e valida desvios e chamadas das transformações habilitadas. Se falhar a validação, descarta a imagem e tenta instrumentar a entrada intacta. Conferir no log quais flags foram aplicadas e se houve fallback. Para reverter, desligar a flag no manifesto carregado pelo jogo e reiniciar a partir da DLL original.

## 3. Transformações e regressões a investigar

### Falha de rota fora da câmera

Manter os guardas `r.DoRouteFail` e `CheckPlayRouteFailFrequency()`. Antes de consultar portas ou chamar `GetRouteFailPath`, voltar pelo retorno antecipado existente somente quando o Sim não é ativo nem selecionável, possui autonomia, está em LowLOD e a consulta atual de visibilidade é negativa. A propriedade [IsSufficientlyOnScreenForHighLODSimulation](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Autonomy.cs#L472) pode reutilizar o resultado por 60 ticks. A segunda verificação usa [public static bool IsObjectOnScreen(ObjectGuid scriptHandle)](../decompiled/cs/SimIFace/Sims3/SimIFace/World.cs#L2969) para proteger a mudança rápida de câmera.

O chamador `DoRoute` em 1562–1569 continua adicionando `ExitReason.RouteFailed` e retornando falso. O desvio suprime a caminhada e os planos da reação, inclusive diante de portas trancadas. Pode mudar onde o NPC fica após a falha. Não muda o plano original, a política de novas tentativas de GoHome ou o detector de Sims presos.

**Aceite no jogo** — Testar NPC oculto, NPC visível, ativo, outro membro selecionável, zoom, pets e portas de resort. Verificar o resultado da falha e a continuidade da fila. Acompanhar probes 16–20, 22 e 23, tempo por falha e recorrência por ator. O probe 22 continua contando a entrada inclusive no retorno curto. A marca de câmera do profiler usa LOD e pode diferir do teste de visibilidade imediato.

### Saída de porto

[Houseboat.cs:1710](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Objects/Island/Houseboat.cs#L1710) declara `public bool LeavePort(Sim driver)`. O método pode falhar por bloqueio da área de atracação, espera por segurança ou falha da rota. Seu `finally` mantém a limpeza do porto. O IL original em `MoveToPort.Run` descarta o booleano por `pop`.

Trocar o descarte por um desvio em caso de sucesso. Se falhar, chamar uma vez `EndCommodityUpdates(false)`, depois `StandardExit(false, false)` e retornar falso. A interação já havia executado `StandardEntry(false)` e `BeginCommodityUpdates()`. Evitar `SetPortGangway`, atualização do botão e continuação para o novo porto nesse ramo. Sucesso e barco já fora do cais seguem pelo caminho original.

**Aceite no jogo** — Repetir A → B com saída bloqueada e depois livre. Confirmar vínculo com A na falha, fila utilizável e vínculo com B apenas no sucesso. Testar também partida no mar e salvar/recarregar uma cópia. O patch não repara vínculos já incorretos no save.

### Giro em barcos

Trocar apenas o retorno literal falso por verdadeiro após `isinst Sims3.Gameplay.Objects.Vehicles.SittingInBoat`. Preservar o teste nulo e as demais posturas e espécies. Em `Terrain.cs:11668–11725`, isso evita criar o jig e testar a colocação em `CanTurnInPlace`. Também antecipa o retorno de `PreModifyRouteForSpecies`, que nesse caso deixa de marcar `IgnorePrivateFootprints`. O teste de giro passa a admitir a manobra sentado no barco.

**Aceite no jogo** — Verificar giro junto ao píer, desembarque, transição água/terra, bloqueios e replans. Comparar cavalos, cães e cervos em terra. Conferir chamadas de criação do jig em uma captura específica se disponível. Os probes de rota fornecem somente evidência indireta desse custo.

### Lotes e pulsos ociosos

1. `Lot.UpdateReactions` já retornava para lista vazia. Antecipar esse teste no chamador de simulação completa, após atualizar o relógio, e saltar somente a chamada quando `mReactions.Count == 0`. Manter a atualização de zumbis, os alarmes e o ramo parcial que já verifica `mBroadcastersWithSims`.
2. Para exatamente um broadcaster, guardar o único elemento na variável local e processá-lo pelo mesmo corpo sem `ToArray()`. Encaminhar todos os caminhos à limpeza original. Para dois ou mais, preservar a cópia porque callbacks podem alterar a lista. A ausência de moradores ou de Sims locais não permite congelar a duração dos broadcasts.
3. Em `PulseSims`, manter lotes parciais de candidatos e atualizar o raio quando requerido. [GetInRadiusSims:422](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/ReactionBroadcaster.cs#L422) consulta por posição e raio, inclusive além do limite do lote. Apenas quando o raio recém-consultado, `SimsAlreadyConsidered` e `mSimsReacting` estão vazios, ir diretamente a `DrawDebug`. Isso evita a cópia do dicionário e o vetor de chaves. A consulta espacial e suas alocações permanecem. Um raio vazio no pulso anterior não autoriza pular a próxima consulta.

**Aceite no jogo** — Medir probes 5 e 6 e alocação por 10 mil ticks. Separar redução de chamadas do probe 5 de redução de custo por chamada. Testar lista vazia, item único que se remove, múltiplos itens, expiração, Sim destruído, entrada pelo lote vizinho, saída do último Sim, montaria, pulsos únicos e processamento em vários ticks. Rejeitar perda ou duplicação de callbacks.

## 4. Isolamento das sessões e validação

O protocolo envia `SessionMeta` no início e em cada reconexão. [TelemetryAggregator.RecordSessionMeta](../src/Companion64/Telemetry/TelemetryAggregator.cs) compara o PID anterior com o recebido sob o mesmo lock do snapshot de exportação. Um PID diferente reinicia índices de frames, janela móvel, contadores, memória, base de tempo, hotspots, rotas e atores antes de contar o primeiro pacote novo. Mantém a conexão. Uma reconexão com o mesmo PID preserva os dados. A regra por PID não distingue dois processos que reutilizem o mesmo número sem outra sessão intermediária. Exportar A antes de iniciar B para conservar ambos os relatórios.

**Verificação offline realizada** — Flags isoladas com profiler, Onda 2 sem profiler e sete otimizações juntas com profiler. O verificador da Fase 1 conferiu as referências CLR 2.0 e os 24 probes em ScriptCore e GameplaySystems. Um ensaio temporário do Companion64 gravou 120.001 frames, repetiu o PID, trocou PID e frequência QPC e leu JSON e ambos os CSVs. O primeiro frame de B teve índice zero e os dados de A ficaram fora dos exports.

**A/B pendente** — No perfil isolado de benchmark, restaurar a mesma cópia de Isla Paradiso, Speed 3, horário, câmera, clima e mods. Usar a Onda 1 como A. Alternar A/B com cada flag isolada e depois o conjunto, cinco pares por cenário após aquecimento, em janelas de 10 mil ticks. Exportar uma etiqueta por execução. Registrar hashes, P95/P99, picos, duração e chamadas por probe, alocação positiva estimada e falhas por NPC. Comparar com dispersão A/A e tempo de simulação avançado. Manter desligado qualquer patch com regressão funcional ou ganho inconclusivo. Julgar a correção do porto também pelo vínculo preservado em falhas reproduzíveis.
