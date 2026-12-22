# Protocolo MQTT da CodeControl Acquisition, versão 1

Contrato entre a placa CodeControl Acquisition 4AI/4DI e o CodeControl Insight. Serve de referência para o firmware. O usuário final nunca vê tópicos nem JSON. Exemplos prontos de cada mensagem estão em [`exemplos/`](exemplos).

> A versão 1 foi definida junto com o aplicativo e validada com as placas simuladas. Ela ainda precisa ser implementada no firmware da placa real.

## Conexão

| Item | Valor |
|---|---|
| Versão do MQTT | 3.1.1 ou 5.0 |
| Porta | 1883 por padrão, ou a definida em Configurações > Comunicação MQTT |
| Usuário e senha | Obrigatórios. O aplicativo gera uma senha aleatória no primeiro uso e a mostra na tela |
| Client ID | Igual ao identificador da placa (`deviceId`). O broker interno recusa outro valor |
| TLS | Opcional no broker interno, ligado por padrão em brokers externos |

A pessoa digita endereço, usuário e senha na página de configuração da própria placa. O broker interno só aceita endereços de rede privada, e cada placa só publica e assina os próprios tópicos.

### Identificador da placa

Permanente, gravado de fábrica, de 3 a 64 caracteres: letras, números, `_` e `-`, começando por letra ou número. Exemplo: `CC-AQ-0001`. A placa o anuncia pela rede, então ele pode ser recuperado sem a etiqueta ou a embalagem.

## Tópicos

`codecontrol/{deviceId}/{assunto}`

| Assunto | Direção | Retida | QoS | Quando |
|---|---|---|---|---|
| `info` | placa para app | sim | 1 | Ao conectar e quando a associação mudar |
| `status` | placa para app | sim | 1 | `online: true` ao conectar; `online: false` como Last Will |
| `telemetry` | placa para app | não | 1 | Periodicamente, 1 s por padrão |
| `events` | placa para app | não | 1 | Opcional, assim que uma entrada digital mudar |
| `config` | app para placa | não | 1 | Comandos |
| `config/ack` | placa para app | não | 1 | Resposta a cada comando |

Em um broker externo o prefixo `codecontrol` pode ser trocado nas opções avançadas. O broker interno usa sempre `codecontrol`.

## Regras gerais

- JSON em UTF-8, com no máximo 64 KB e 8 níveis.
- `schemaVersion` (número 1) e `deviceId` (igual ao do tópico) são obrigatórios em tudo que a placa envia. Sem eles a mensagem é ignorada.
- Campos desconhecidos são ignorados. Por isso é possível acrescentar campos sem mudar a versão.
- Uma mudança incompatível exige outro `schemaVersion`. O aplicativo recusa versões que não conhece.

## `telemetry`

| Campo | Tipo | Obrigatório | Significado |
|---|---|---|---|
| `bootId` | texto | recomendado | Novo a cada inicialização. Separa reinício de mensagem repetida |
| `sequence` | inteiro | recomendado | Cresce a cada mensagem. Descarta duplicadas e identifica atrasadas |
| `timestamp` | ISO 8601 UTC | não | Horário da leitura. Omita enquanto a placa não tiver relógio sincronizado: o aplicativo usa o horário de recebimento e marca a leitura como "relógio incerto" |
| `analog` | objeto | sim | `AI1` a `AI4` em **mA**. `null` indica falha de leitura |
| `digital` | objeto | sim | `DI1` a `DI4`, nível elétrico: `true` acionada |
| `counters` | objeto | recomendado | Pulsos acumulados na placa |
| `runtimeSeconds` | objeto | recomendado | Segundos acumulados com a entrada acionada |
| `rssi` | inteiro | não | Sinal do Wi-Fi em dBm |
| `uptimeSeconds` | inteiro | não | Tempo desde a inicialização |

**A placa envia sempre o sinal bruto.** Escala, unidade, inversão lógica e alarmes pertencem ao aplicativo.

**Contadores são acumulados, nunca incrementos.** O aplicativo soma a diferença entre mensagens, então uma queda de rede não perde pulsos desde que a placa continue contando. Se o valor diminuir, ele entende que a placa reiniciou e soma o que foi contado desde então. Guardar os contadores em memória não volátil evita perder os pulsos entre a última mensagem e uma queda de energia. O mesmo vale para `runtimeSeconds`.

## `events`

Mesmo formato de `telemetry`, só com o que mudou. Usa a mesma `sequence`. Melhora o horário das mudanças de estado, mas é opcional: sem ele o estado vem pela telemetria.

## `status`

`{"schemaVersion":1,"deviceId":"CC-AQ-0001","online":true}`

A mesma mensagem com `online: false` e `reason: "lastWill"` deve ser registrada como Last Will, com retenção. Além dela, o aplicativo considera a placa offline após 15 segundos sem telemetria, tempo ajustável.

## `info`

| Campo | Significado |
|---|---|
| `model` | `CC-ACQ-4AI4DI`. Outros modelos não são oferecidos para associação |
| `firmware`, `hardwareRevision` | Textos mostrados no diagnóstico |
| `capabilities` | Comandos aceitos: `pair`, `identify`, `config` |
| `pairing.owner` | Instalação à qual a placa está associada, ou `null` |
| `pairing.requiresCode` | `true` se a placa exigir código de autorização |

## Comandos

Todo comando tem `schemaVersion`, `requestId` e `action`. A placa responde em `config/ack` com o mesmo `requestId` e `result`.

| `action` | Campos | Efeito | Prazo da resposta |
|---|---|---|---|
| `pair` | `installationId`, `proof` | Associa a placa à instalação | 60 s, para permitir um botão físico |
| `release` | `installationId` | Desfaz a associação | 8 s |
| `identify` | | Pisca o LED por alguns segundos | 8 s |
| `configure` | `publishIntervalSeconds`, `counterEdges` | Intervalo de envio e borda de contagem: `rising`, `falling` ou `both` | 8 s |

Valores de `result`: `accepted`, `codeRequired`, `codeInvalid`, `ownedByOther`, ou outro texto com a explicação em `message`.

### Autorização

1. Placa livre e sem código: `pair` é aceito, pois ela já provou conhecer a senha do broker.
2. `requiresCode: true`: a pessoa digita o código mostrado na página da placa. O código não trafega. O aplicativo envia `proof`, que é o HMAC-SHA256 em hexadecimal minúsculo, com o código como chave, do texto `{requestId}|{deviceId}|{installationId}`.
3. Placa com outro `owner`: responda `ownedByOther`. A restauração de fábrica deve limpar o `owner`.

Placas que não anunciam `pair` são associadas só no aplicativo.

### Etiqueta QR (futura)

Conteúdo reservado: `ccaq:1:{deviceId}` ou `ccaq:1:{deviceId}:{código}`. Ela nunca é indispensável.

## Checklist do firmware

- [ ] Client ID igual ao `deviceId`
- [ ] Last Will retido em `status`
- [ ] `info` e `status` retidos ao conectar, e assinatura de `config`
- [ ] `bootId` novo a cada partida e `sequence` crescente
- [ ] Contadores acumulados em memória não volátil
- [ ] `timestamp` só depois de sincronizar o relógio
- [ ] Reconexão automática com espera crescente
