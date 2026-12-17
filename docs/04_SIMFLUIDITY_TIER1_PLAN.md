# 04 — SimFluidity | Plano técnico dos três primeiros patches Tier 1

**Estado** — Projeto para TS3 1.67.2.024037. Assinaturas e fluxos conferidos no C# decompilado. A inspeção do IL original, a implementação e os benchmarks ainda estão pendentes. Nenhum ganho ou compatibilidade com mods foi demonstrado.

O [dossiê da Fase 0](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md) identifica três custos locais. O [guia da Fase 1](03_PHASE1_COREBRIDGE_GUIDE.md) define o ambiente para medir a linha de base na Fase 2 e repetir o ensaio na Fase 3. Manter os três interruptores propostos desligados por padrão e independentes dos probes.

| Ordem | Achado | Alteração proposta | Evidência decisiva |
|---|---|---|---|
| 1 | B-01 | Aumentar o intervalo de espera apenas para NPC LowLOD elegível | Menos retomadas por Sim sem prejudicar promoção para HighLOD ou filas |
| 2 | A-01 | Substituir a lista temporária por 11 consultas tipadas | Mesmos valores de UI e zero alocações no corpo otimizado |
| 3 | B-02 | Evitar a fábrica de interação em alvos comuns auditados | Menos instâncias com pontuação, efeitos e escolhas preservados |

## 1. Contrato de resolução

Os três corpos pertencem a `Sims3GameplaySystems.dll`. Caminhos relativos a [decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/). As linhas abaixo servem para revisão humana. Resolver por metadados e fluxo de controle no buffer recebido, sem depender de linhas, nomes de variáveis locais, tokens fixos ou offsets.

| Arquivo e linha | Tipo completo | Declaração C# exata |
|---|---|---|
| [Actors/SimUpdate.cs:119](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Actors/SimUpdate.cs#L119) | `Sims3.Gameplay.Actors.SimUpdate` | `public override void Simulate()` |
| [Autonomy/Motives.cs:618](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Motives.cs#L618) | `Sims3.Gameplay.Autonomy.Motives` | `public void UpdateMotiveLerp(float simMinutesPassed)` |
| [Autonomy/Autonomy.cs:1705](../decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/Autonomy/Autonomy.cs#L1705) | `Sims3.Gameplay.Autonomy.Autonomy` | `public float CalculateScoreForObjectInteraction(InteractionObjectPair iop, out ScoreDebugInfo tradeoffScore)` |

Exigir método de instância, não genérico, com corpo. Em Cecil, os retornos são respectivamente `System.Void`, `System.Void` e `System.Single`. Parâmetros em ordem, sem o receptor implícito.

1. `()`
2. `(System.Single)`
3. `(Sims3.Gameplay.Autonomy.InteractionObjectPair, Sims3.Gameplay.Autonomy.ScoreDebugInfo&)`. Conferir `ByReferenceType` e `IsOut`. A sobrecarga `public float CalculateScoreForObjectInteraction(InteractionObjectPair iop)` em 1699 só delega. Não instrumentar ambas para contabilizar o mesmo candidato.

## 2. B-01 — Espera de SimUpdate

### Diagnóstico revisado

Em `Actors/SimUpdate.cs:139–153`, o relógio redefine o limite por tick e transfere a contagem HighLOD. O atraso local começa em zero. Cada HighLOD incrementa `sNextHighLODCount`, mas só os dois admitidos recebem o atraso calculado a partir de `kSimUpdateSleepTicks` (tunable, padrão 5u) e `sHighLODCount`. O excedente tenta de novo com atraso zero. O ramo LowLOD em 281–298 pode ocultar o Sim. Ambos passam por `mSim.InteractionQueue.UpdateTimer(num)`.

O ativo executa um `do/while` com `Simulator.Sleep(0u)` em 306, recalcula o delta e interpola humor e motivos até o prazo. Só o não ativo chega a `Simulator.Sleep(num3)` em 317. A assinatura em `decompiled/cs/SimIFace/Sims3/SimIFace/Simulator.cs:452` é `public static void Sleep(uint tickCount)`. É uma espera cooperativa. A frequência real de retomada e o custo por tick precisam ser medidos.

### Transformação proposta

1. Reconhecer o teste de `Autonomy.IsRunningHighLODSimulation` (getter em `Autonomy/Autonomy.cs:536`), os dois caminhos HighLOD e as duas chamadas a Sleep. Registrar a decisão original em um local booleano por iteração, sem repetir o getter. Não inferir LOD de atraso zero.
2. No ramo não ativo, imediatamente antes de consumir o atraso, aplicar a regra abaixo. Manter a chamada única para que o probe continue vendo o argumento efetivo.

   ```csharp
   // Pseudocódigo dentro do ramo não ativo. lowLod vem do desvio original.
   if (lowLod && delay == 0u && !mSim.IsSelectable && !mSim.IsRouting)
       delay = lowLodTicks;
   Simulator.Sleep(delay);
   ```

3. Experimentar 5 e 15 ticks em execuções separadas. Usar 30 apenas como teste de limite. Escolher o menor intervalo com benefício reproduzível. Preservar validações, visibilidade, deltas, contadores, limite de dois, fórmula e tratamento de exceções. Não acrescentar jitter que consuma o RNG do jogo.
4. **Divergência do dossiê** — preservar o retry HighLOD excedente. Adiá-lo por 15–30 ticks também altera a amostragem de demanda e pode atrasar Sims visíveis. Qualquer mudança nesse grupo requer ensaio separado de distribuição de vagas e espera máxima por Sim.

### Risco e aceite

`ActorSystems/InteractionQueue.cs:1433–1443`, `public void UpdateTimer(float timePassed)`, desconta o delta e pode emitir `ExitReason.Finished`. O delta acumulado recupera tempo, mas o aviso pode chegar tarde. No arquivo examinado só foi encontrada atribuição explícita de `false` a `mInteractionTimerRunning`. Confirmar em execução se o caminho é atingido. Se houver atraso funcional, restringir a filas vazias e repetir o ensaio ou manter desligado.

Comparar LowLOD parado e em rota, selecionável, troca de ativo, zoom rápido, entrada e saída de lote residencial, pausa, reset e mais de dois HighLOD simultâneos. Contar retornos de Sleep por Sim por mil ticks, intervalos reais, espera até a primeira atualização HighLOD e até recuperar opacidade. Exigir menos retomadas elegíveis, argumentos originais nos grupos excluídos, nenhuma fila travada ou invisibilidade persistente. Em reprodução controlada, rejeitar atraso adicional de promoção superior ao intervalo configurado ou piora de atendimento dos HighLOD já visíveis.

## 3. A-01 — Interpolação sem lista temporária

`Autonomy/Motives.cs:320,618–640` mostra `private Dictionary<int, Motive> mMotives` e a cópia de todos os valores para `new List<Motive>(mMotives.Values)`. O filtro usa o campo público `Motive.Commodity`, não a chave. Em `Autonomy/Motive.cs:834–851`, `public void UpdateMotiveLerp(float simMinutesPassed)` só aproxima `mUIValue` de `mValue` por aritmética e saturação. Isso permite mudar a ordem no código examinado. Preservar o método singular. Excluir `public void UpdateMotives(float simMinutesPassed, Sim sim)`, cuja cópia em 648 atravessa atualizações e possíveis yields.

### Transformação proposta

Confirmar a correspondência chave → commodity em criação, remoção e restauração de saves (`Motives.cs:727–744` e caminhos de carga). Verificar no IL a independência do método singular. Para corpos modificados por mods ou invariantes sem comprovação, conservar a cópia original. Uma chave divergente, nulo ou duas entradas para a mesma commodity podem mudar o resultado.

Gerar no próprio corpo plural onze blocos sequenciais com um local `Motive` reutilizado. Ler as constantes do enum da DLL alvo, validar que são distintas e emitir, para cada uma, o equivalente a:

```csharp
Motive item;
if (mMotives.TryGetValue((int)CommodityKind.Bladder, out item))
    item.UpdateMotiveLerp(simMinutesPassed);
```

Os onze membros aparecem em `Motives.cs:625–635`.

| Grupo | Membros de `CommodityKind` |
|---|---|
| Básicos | `Bladder`, `Hunger`, `Energy`, `Hygiene`, `Fun`, `Social` |
| Especiais | `MagicFatigue`, `VampireThirst`, `AlienBrainPower`, `MermaidDermalHydration`, `AuraPower` |

Reutilizar a referência fechada de `Dictionary<int, Motive>.TryGetValue` já presente na classe. Emitir `ldloca` para o argumento de saída e desviar em caso de ausência. Passar o mesmo `float`, sem conversão. Não criar array de chaves, delegates, iteradores ou boxing. Ao substituir o corpo reconhecido, remover também os locais e o `finally` exclusivos do enumerador antigo. Recusar regiões de exceção desconhecidas.

### Verificação e aceite

Comparar estado após cada chamada com a versão original em cópias idênticas. Cobrir dicionário vazio, subconjuntos, onze tipos juntos, tipos ignorados, remoção e reinserção, troca de Sim e transformação sobrenatural. Testar delta zero, pequeno e suficiente para atingir o alvo, nos dois sentidos. Exigir igualdade bit a bit de `mUIValue`, nenhuma mudança em `mValue` e uma chamada por motivo elegível presente.

Inspecionar o IL gerado e medir alocações atribuíveis ao caminho completo após aquecimento em harness compatível com o runtime alvo. Exigir zero bytes por chamada sem o custo dos probes. Se faltar medidor por chamada, registrar apenas a eliminação estrutural da lista e deixar a afirmação de zero alocações pendente. Comparar tempo por chamada inclusive em conjuntos pequenos, onde onze buscas podem custar mais que a cópia.

## 4. B-02 — Criação seletiva durante chuva e granizo

Em `Autonomy/Autonomy.cs:1733–1735,1902–1918`, o alvo é `iop.Target`, `sim2` é o cast para `Sim` e `isOutside` já foi calculado. A fábrica só é avaliada com Seasons habilitado, Rain ou Hail, busca `AutonomySearchType.Autonomy`, exterior e alvo não Sim. A proporção de 99,9% citada no dossiê precisa de contagem por cenário.

| Origem | Contrato conferido |
|---|---|
| `Interactions/InteractionDefinition.cs:27` (interface) | `InteractionInstance CreateInstance(IGameObject target, IActor actor, InteractionPriority priority, bool isAutonomous, bool cancellableByPlayer);` |
| `Interfaces/ICanCountAsBeingIndoors.cs` | `bool IsInteractionConsideredIndoors(InteractionInstance instance);` |
| `Seasons/SeasonsManager.cs:4353` | `public static bool IsShelteredFromPrecipitation(IGameObject obj)` |
| `Seasons/SeasonsManager.cs:4358` | `public static bool IsShelteredFromPrecipitation(IGameObject obj, InteractionInstance ii)` |
| `Seasons/SeasonsManager.cs:4374` | `public static bool IsShelteredFromPrecipitation(Vector3 pos)` |

A versão de dois argumentos só consulta a instância se o alvo implementar `Sims3.Gameplay.Interfaces.ICanCountAsBeingIndoors`. Se a interface não der abrigo, ambas as versões por objeto delegam à posição, que trata lote de mergulho abaixo do nível do mar e cobertura por teto ou piso.

### Transformação proposta

Dentro dos guardas existentes, substituir apenas a expressão de abrigo. O pseudocódigo usa `audited` para indicar uma definição cuja criação pode ser omitida com segurança.

```csharp
bool sheltered;
if (target is ICanCountAsBeingIndoors || !audited)
    sheltered = SeasonsManager.IsShelteredFromPrecipitation(target,
        iop.InteractionDefinition.CreateInstance(target, Actor,
            new InteractionPriority(InteractionPriorityLevel.Autonomous),
            isAutonomous: true, cancellableByPlayer: true));
else
    sheltered = SeasonsManager.IsShelteredFromPrecipitation(target);
if (!sheltered)
    num3 *= SeasonsManager.kRainHailObjectAutonomyScoringMultiplier;
```

1. Localizar a única cadeia fábrica → abrigo de dois argumentos → multiplicador. Inserir o teste antes de empilhar os argumentos. Usar `isinst` e dois caminhos que convergem com um booleano na pilha. Preservar o desvio original e o bloco independente de inventário, inclusive `IDontUseAutonomouslyOutsideInRainObject` e a consulta de abrigo de `mActor`.
2. **Auditar efeitos antes de liberar.** A implementação genérica em `Interactions/InteractionDefinition.cs:357–364,382` chama a fábrica virtual por referência e depois `ConfigureInteraction()`, virtual em `Interactions/InteractionInstance.cs:2116`. Revisar construtor, inicialização, overrides, RNG, registros e eventos. A ausência de uso de `ii` não prova que a criação é inócua.
3. Começar com lista positiva de tipos concretos de definição e implementação verificados por versão. Gerar comparações de tipo exato, sem aceitar subclasses desconhecidas nem fazer reflexão de membros por candidato. Manter o original para definições externas, nulas ou não auditadas. Se a cobertura for baixa ou o teste custar mais que a economia, não ativar. Não alterar a fábrica global nem SeasonsManager.

### Verificação e aceite

Reproduzir tempo seco, neve, Rain, Hail, Seasons desativado, outra busca, interior, Sim externo, objeto exposto, objeto coberto, lote de mergulho, inventário do ator e alvo com interface (ex.: barraca ou iglu, respostas verdadeira e falsa). Incluir definição com efeito observável para provar o fallback. Executar A e B separadamente para evitar duplicar efeitos da fábrica.

Contar candidatos elegíveis, interfaces, definições desconhecidas, chamadas executadas e evitadas nesse ponto. A soma de executadas e evitadas deve igualar os elegíveis. Exigir uma criação no caminho original elegível e zero no otimizado, mesma decisão de abrigo, mesmo score final e `tradeoffScore` equivalente, sem alteração de efeitos ou da escolha sob entradas e RNG controlados.

## 5. Integração futura com a Fase 1

1. Propor seção versionada no manifesto com chaves independentes `lowLodSleepTicks` (0 desliga), `motiveLerp` e `rainHail`. Incluir revisão do transformador e da lista positiva no manifesto efetivo. O guia descreve cache por SHA-256 do buffer e do manifesto. Mudança só no executável pode reutilizar IL antigo.
2. No patcher offline .NET 8 com Mono.Cecil, validar assinaturas, dependências, âncoras únicas e corpos conhecidos antes de editar. Aplicar otimizações **antes** dos probes. Em `src/CoreBridge.Patcher/MethodInstrumenter.cs:245–255` a instrumentação substitui a chamada Sleep por armazenamento local e reconstrói a sequência. A substituição de Motives depois dos probes também apagaria a medição.
3. Trabalhar sobre cópia em memória. Normalizar desvios curtos, preservar alvos de salto e limites de exceção, verificar pilha em junções, `MaxStack`, locais, referências CLR 2.0 e retornos. Serializar, reabrir e conferir cardinalidade dos pontos transformados e probes. Não importar bibliotecas do host .NET 8 no jogo.
4. Registrar por alvo hash, revisão, estado aplicado/ignorado e motivo. Em divergência local, descartar a transformação desse alvo. Em falha de validação global, descartar o buffer modificado e repetir só a instrumentação original sobre entrada intacta. Nunca publicar no cache uma saída parcial inválida. Confirmar que reaplicar não duplica código.
5. Ensaiar offline as oito combinações dos interruptores, com e sem profiler, cache frio/quente e entradas com assinatura, desvio ou corpo incompatível. Com tudo desligado exigir comportamento da Fase 1. Validar carregamento em Mono no perfil isolado antes de medir. Esta etapa é futura e depende de autorização para alterar CoreBridge e testes.

## 6. Protocolo de medição e decisão

O [manifesto atual](../src/CoreBridge.Patcher/corebridge_patches.json) fornece contexto para os três ensaios. As contagens específicas acima são instrumentação adicional proposta, com agregação em memória e sem logs por candidato.

| Probe | O que usar | Limitação |
|---|---|---|
| 8, `SimUpdate.Simulate` | Amostras por LOD em torno de Sleep | Inclui o laço do ativo. Confirmar resolução da tag HighLOD no log, pois o fallback é zero. Separar os dois locais e contar retornos reais. |
| 4, `Motives.UpdateMotiveLerp` | Chamadas, tempo total e por chamada | Tempo e variação do heap não medem bytes por invocação. |
| 10, `ScoreInteractionsForLocalAutonomy(CommodityKind)` | Custo agregado da rodada local | Não identifica a fábrica nem cobre necessariamente todos os chamadores da sobrecarga de score. |

1. Seguir as seções 3–5 do guia. Começar em `_test_profile/clean`, repetir em `_test_profile/benchmark` com save populoso e depois com NRaas ErrorTrap/Overwatch. Nunca usar o perfil pessoal. Registrar hashes, mods, mundo, população, clima, câmera, velocidade e tuning. Verificar se os pontos esperados foram aplicados.
2. Manter o profiler ligado em A e B. Em A desligar os três patches. Em B habilitar um patch por vez e por fim o conjunto. Reiniciar o jogo e recarregar a mesma cópia do save a cada rodada. Alternar AB/BA, aquecer por 60 s e coletar cinco pares de 5 min por cenário, separando 1x de 3x. Manter horário e passagens por 00h/03h equivalentes.
3. Exportar summary JSON, hotspots CSV e frames CSV pelo Companion64 com rótulos únicos, por exemplo `B01_15_B_1x_03`. Comparar deltas pareados, mediana e dispersão das métricas locais, P50/P95/P99, pior 1%, bytes Mono/s, menor bloco livre e falhas de rota. O tick de AlarmManager é uma aproximação da cadência da simulação. O crescimento positivo do heap é indicador agregado.
4. **Critério proposto** — exigir todos os testes funcionais, melhora local em pelo menos quatro dos cinco pares e ausência de regressão repetível de P95/P99 ou memória além da variação A/A medida previamente. Se o efeito ficar dentro do ruído, ampliar a amostra e manter desativado. Reportar ganho local separado de ganho global. Repetir os critérios no conjunto e verificar salvar, sair e recarregar em cópia descartável.
5. **Reversão** — desligar a chave afetada, voltar ao manifesto de referência se necessário, reiniciar com cache correspondente e confirmar no log a ausência da transformação e a presença dos probes. Repetir o cenário de falha. Nenhuma alteração persistente de save, DLL original ou pacote de gameplay faz parte do desenho.
