# 07 — SimFluidity | Onda 4, planejamento de rotas e autonomia em Speed 3

**Estado** — Revisão 4 implementada para TS3 1.67.2.024037 e verificada offline. Faltam medições ao vivo da Onda 4. Os parâmetros abaixo são hipóteses para o Teste E.

## 1. Evidência e limites do Teste D

Em Isla Paradiso, PID 16084, 24.085 simTicks, o usuário observou melhora em Speed 1 e 2, queda de 74,3% no custo de `AlarmManager.Simulate` por 10 mil ticks e `routePlanFailRate` de 15,4%. Manter os controles da [Onda 3](06_SIMFLUIDITY_WAVE3_PLAN.md) constantes para investigar os gargalos restantes do [dossiê](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md).

| Observação relatada em Speed 3 | Hipótese verificável |
|---|---|
| `Plan` 30,8 s, `ReplanFromPoint` 19,8 s, `CheckAndUpdateForHouseboats` 15,3 s, `PlanFromPoint` 12,6 s | Parte dos planos se repete antes da execução da rota. Interromper apenas sequências com falhas reais para a mesma área. |
| NPC `0x374A0055517A5910` com 114 falhas, 286 eventos de rota e 7 chamadas a `GoHome.Run`. Foram observadas 21 chamadas a `DoRouteFailureBehavior` | A reação à falha cobre só parte das tentativas. Usar o ID como caso de acompanhamento, sem especializá-lo no código. |
| 55–65 despertares simultâneos, cerca de 10 ticks por frame e sono fixo de 15 ticks | Variar a espera por ator e por iteração. Medir concentração e frequência separadamente. |
| `Autonomy.Update` somou 64,6 s, com máximo de 10,57 s | Limitar o início de atualizações LowLOD consecutivas. Investigar separadamente chamadas individuais longas. |

Os 79,7 s somados incluem métodos aninhados. Um pós-processamento de barco pode replanejar dentro do plano externo. Os 435 s acumulados de `GoHome.Run` em três minutos também podem incluir espera e tarefas sobrepostas. Esses tempos não demonstram 79,7 s exclusivos de C++ nem permitem calcular a fração exata dos travamentos.

## 2. Ativação e reversão

O [manifesto](../src/CoreBridge.Patcher/corebridge_patches.json) mantém `schemaVersion=1`, `enabled=true`, os 24 probes e todas as otimizações desligadas por padrão. Cada nova flag exige `simFluidityRevision >= 4`.

| Flag | Padrão | Efeito quando ligada |
|---|---|---|
| `lowLodSleepJitter` | `false` | Soma de 0 a 10 ticks à base LowLOD. Com `lowLodSleepTicks=0`, usa base 15. |
| `routePlanStormBreaker` | `false` | Após três falhas reais em até 900 ticks, suspende novos planos equivalentes por 300 ticks. Independe de `routeStormBackoff`. |
| `autonomyTickBudget` | `false` | Compartilha 10 ms por tick entre instâncias de autonomia. Independe de `alarmFrameBudget`. |

[AssemblyPatcher](../src/CoreBridge.Patcher/AssemblyPatcher.cs) aplica as [transformações](../src/CoreBridge.Patcher/SimFluidityPatches.cs) antes de instrumentar os métodos e valida o IL serializado. A chave do cache inclui o SHA-256 do original e o SHA-256 dos bytes completos do manifesto. Usar a mesma revisão do patcher e do manifesto no caminho efetivo do jogo e reiniciar a sessão após cada alteração. Para voltar a D, manter as flags anteriores e `lowLodSleepTicks=15`, desligar as três novas e reiniciar.

O controle de planos depende das duas imagens auditadas. Conferir a aplicação em ambas nos logs. Uma imagem desconhecida recebe aviso e fica sem a otimização correspondente. Se apenas a parte de GameplaySystems for aplicada, faltam os registros de planos. Se apenas ScriptCore for aplicado, falta o par de callbacks e o planejamento segue normalmente.

| DLL original | SHA-256 auditado |
|---|---|
| Sims3GameplaySystems.dll | `1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5` |
| ScriptCore.dll | `D819DF03E3E6D28C5C79334F7A69D92CEF80FE6A98411D1F98F21B6169677F68` |

## 3. Distribuição dos despertares

Em [SimUpdate.Simulate()](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimUpdate.cs#L119), assinatura `public override void Simulate()`, preservar a decisão HighLOD da iteração, o laço de UI do ativo e qualquer atraso já calculado pelo jogo. Só alterar o argumento do segundo [Simulator.Sleep(uint tickCount)](../decompiled/cs/SimIFace/Sims3/SimIFace/Simulator.cs#L452) quando o atraso original é zero e o Sim é LowLOD, não ativo, não selecionável e fora de rota.

Misturar `ObjectId.mValue` com o [long TicksElapsed()](../decompiled/cs/SimIFace/Sims3/SimIFace/Simulator.cs#L263) já lido na iteração. Usar os 32 bits altos do produto de 64 bits sem verificação de overflow de `(id ^ tick) * 0x9E3779B97F4A7C15`. O resto por 11 dá o acréscimo. Reduzir o divisor perto de `uint.MaxValue` para impedir que a soma volte a zero. Não consumir o gerador aleatório do jogo.

Com base 15, o intervalo de 15–25 atravessa o limite de 20 ticks. A variação por iteração permite que dois Sims que acordaram juntos se separem depois. A média nominal sobe para 20 ticks, o que pode reduzir a frequência de atualização. Incluir um controle fixo de 20 ticks para estimar esse efeito.

## 4. Interrupção de planos repetidos

### Entradas auditadas

Todos os métodos abaixo são `public override` e retornam `Sims3.SimIFace.RoutePlanResult`. O ponto de partida dos métodos com parâmetro pode mudar entre tentativas e fica fora da chave.

| Método em ScriptCore.Route | Chamada nativa protegida |
|---|---|
| [Plan()](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L900) | `Route_Plan` |
| [PlanFromPoint(Vector3 startPosition)](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L928) | `Route_PlanFromPoint` |
| [Replan()](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L957) | `Route_Replan` |
| [ReplanFromPoint(Vector3 fromPt)](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L984) | `Route_ReplanFromPosition` |

ScriptCore não referencia GameplaySystems. [SimRoutingComponent.SimStartup e SimShutdown](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L820) publicam e removem um par de `Predicate<Sims3.SimIFace.Route>` no `AppDomain` com a chave `CoreBridge.SimFluidity.v4.Plan`. A consulta e o registro compartilham o histórico do componente. Isso evita uma referência circular e permite validar a seleção do jogador a cada decisão.

1. Após [IsDestObjectInvalid()](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L883), antes de `AboutToPlanCallback`, resolver [Follower](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L77) e seu `Target`. Exigir um Sim com componente próprio e `ObjectId` válido. Ignorar veículo, barco, proxy ausente e manobra de passarela em andamento. Se [IsActiveSim ou IsSelectable](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/Sim.cs#L46483) for verdadeiro, limpar as duas contagens e liberar o plano.
2. Usar [GetApproximateOriginalDestination()](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L1332), que lê o ponto mantido por [AddDestination](../decompiled/cs/ScriptCore/ScriptCore/Route.cs#L812). Ignorar origem, valores não finitos e `OutOfWorld`. Uma rota copiada sem ponto útil continua pelo fluxo original.
3. Guardar o GUID e duas áreas no componente, em sete campos transitórios sem referências a objetos do mundo. Agrupar por distância 3D até 8 unidades do primeiro ponto de falha. Uma terceira área substitui a mais antiga. Troca de GUID zera as duas contagens. Retrocesso do relógio ou expiração invalida o registro.
4. Em plano liberado, executar o fluxo completo e registrar o resultado final após `PostPlanCallback`, inclusive reparos e possíveis alterações do destino. Sucesso limpa a área correspondente. A terceira falha em até 900 ticks desde a primeira inicia 300 ticks de suspensão. No limite de 300, permitir nova tentativa.
5. Durante a suspensão, zerar `mRoutePlanResult` e definir `mType=FailedBecausePlannerAborted` (3). Retornar antes do C++, sem marcar o objeto permanentemente inválido, sem executar os callbacks do plano e sem renovar o prazo. A consulta não faz `Sleep`. O tratamento posterior da Onda 3 continua disponível caso a falha chegue ao executor.

### Volta para casa e barcos

Em [GoHome.Run()](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Core/GoHome.cs#L261), `protected override bool Run()`, preservar a primeira sequência de planejamento, a verificação de chegada, a validação de seguidores e o cancelamento. Se `SimFollowers == null`, o ator estiver fora do controle do jogador e a rota anterior estiver sob suspensão, seguir para o epílogo original de falha. Isso evita duas novas chamadas a `PlanToLot`, inclusive a que habilita planejamento por água. O epílogo conserva as regras de `ExitReason` e `NumFail`.

[PostPlanRouteCallback(Route r, string routeType, string result)](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L2184) pode chamar [private static void CheckAndUpdateForHouseboats(Route r)](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimRoutingComponent.cs#L2342), que trata passarelas e pode iniciar novos planos. O corte ocorre a montante, nas repetições suspensas. Planos reais mantêm o controle de recursão, reparos, inserção de subcaminhos e callbacks de embarque e desembarque.

**Risco a medir** — Pontos vizinhos e opções diferentes de água ou acesso podem compartilhar a mesma área. Uma alternativa válida pode ficar temporariamente indisponível. Verificar recuperação com o porto desbloqueado, troca de modo de transporte e várias tentativas de voltar para casa. A proteção direta do jogador usa o Sim resolvido como seguidor do plano. Testar também montaria e deslocamentos em grupo.

## 5. Orçamento de autonomia

[Autonomy.Update()](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Autonomy.cs#L990), `public void Update()`, calcula o intervalo com `SimClock.ElapsedTimeInMinutes(ref mLastTime)`. Inserir a decisão após os filtros de tempo originais e antes de `Motives.UpdateMotives`.

- Renovar o saldo estático a cada mudança de `Simulator.TicksElapsed()` com `QpcFrequency()/100`. Medir via `QpcNowTicks()` o corpo das atualizações admitidas até a saída normal. Se outra chamada já abriu um novo saldo durante uma suspensão, descartar a medição antiga.
- Mesmo sem saldo, admitir ativos, selecionáveis e HighLOD. Para LowLOD elegível, reutilizar o caminho original que restaura `mLastTime` e retorna. A próxima atualização admitida recebe o intervalo acumulado. Após três adiamentos consecutivos da mesma instância, liberar a quarta chamada elegível e zerar o contador.
- [RunAutonomy(bool addToQueue)](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Autonomy.cs#L1070) pode continuar avaliando interações com o estado anterior. O adiamento não interrompe a pontuação nem cria uma tarefa adicional. Conferir necessidades, humor, buffs e carreiras após a recuperação.

Os 10 ms são um orçamento flexível por tick de simulação. Um frame pode incluir vários ticks. O mecanismo não interrompe uma chamada já iniciada e pode exceder o limite para garantir progresso. Um pico individual de 10,57 s ainda exige investigação se persistir.

## 6. Verificação offline e Teste E

Build Release do patcher e aplicação com `--strict` sobre cópias das duas DLLs originais. O cenário OFF é o manifesto distribuído. ON usa `lowLodSleepTicks=15` e as onze flags booleanas de otimização ligadas. O profiler permaneceu habilitado nos dois casos.

| Cenário | GameplaySystems | ScriptCore | PatcherVerifier verify-patched |
|---|---|---|---|
| OFF | 16/16 | 8/8 | 24/24, IL e referências CLR 2 verificados |
| ON | 16/16 | 8/8 | 24/24, IL e referências CLR 2 verificados |

Também foram aplicadas as flags novas individualmente em GameplaySystems e o conjunto completo sem probes nas duas DLLs. Um ensaio temporário interpretou o IL gerado sem probes com chamadas simuladas. Cobriu isolamento por ator e área, expiração, sucesso, troca de seleção, passarela, ausência de proxy ou callbacks, resultado de aborto, saldo compartilhado, restauração de tempo e progresso após três adiamentos. Não executou o Mono nem o planejador nativo do jogo.

Em modelo sintético de 60 GUIDs consecutivos a partir do NPC observado, 600 frames com avanço de 10 ticks e descarte dos 30 primeiros, cada ator acordou no primeiro frame que atingiu o prazo. Com espera fixa de 15, P99 e máximo foram 60 despertares por frame, média 30. Com variação de 15–25, P99 foi 33, máximo 40 e média 24,73. Esse modelo ilustra o efeito do arredondamento pelo frame. A distribuição real depende do agendador.

**Teste E proposto** — Repetir pares alternados no mesmo save, horário, clima, câmera, mods e Speed 3. Usar D como controle, testar cada flag isoladamente, o atraso fixo de 20 e depois as três juntas. Exportar separadamente por PID. Comparar três minutos e janelas equivalentes em simTicks, normalizando custos por 10 mil ticks.

| Medição | Como decidir |
|---|---|
| Frames e LowLOD | Comparar P95, P99, pior 1%, simTicks por segundo e distribuição dos despertares por frame no probe 8. Exigir melhora de cauda além da variação entre repetições, sem reduzir a progressão da simulação. |
| Rotas | Avaliar probes 16–20, 22 e 23, duração por método, distribuição por ator, falhas e retorno para casa. Os probes de entrada contam abortos sintéticos. Uma queda de custo precisa ser corroborada por duração e recuperação. Para quantificar chamadas C++ evitadas exatamente, seria necessário um contador na fronteira nativa. |
| Autonomia | Acompanhar probe 7, custos acumulados, máximos individuais, atrasos e atualização de estado após um ciclo adiado. Se o máximo persistir, separar custos internos e tempo em suspensão. |
| Regressões | Repetir em Speed 1 e 2, testar troca de família, seleção durante suspensão, rota nova, embarque, desembarque e retorno após desbloqueio. Conferir alarmes, reações e alocação por tick. Reverter a flag responsável por perda de progresso, falha no Sim controlado ou piora consistente da cauda. |
