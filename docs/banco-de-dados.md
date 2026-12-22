# Estrutura do banco de dados

## Banco local (SQLite)

Arquivo `%LOCALAPPDATA%\CodeControl\Insight\insight.db`, em modo WAL. As migrações do EF Core rodam na abertura e o aplicativo faz uma cópia do banco antes de aplicar uma migração nova. A demonstração usa `Demo\insight-demo.db`, sempre separado.

### Cadastros (EF Core)

| Tabela | Conteúdo |
|---|---|
| `Devices` | Dispositivos: nome, local, `HardwareId` (único), firmware |
| `Variables` | Oito canais por dispositivo. `Analog` e `Digital` guardam a configuração em JSON |
| `AlarmRules`, `AlarmEvents` | Regras e ocorrências, com reconhecimento |
| `Dashboards`, `DashboardWidgets` | Painéis e componentes, com opções em JSON |
| `Users` | Usuários. A senha fica como hash PBKDF2 com sal |
| `AuditLog` | Quem fez o quê e quando |
| `Settings` | Configurações em JSON. Senhas cifradas pela DPAPI do Windows |

### Histórico (SQL direto, em lote)

| Tabela | Chave | Conteúdo |
|---|---|---|
| `AnalogSamples` | `VariableId, SourceMs` | Valor bruto em mA, valor convertido e qualidade |
| `DigitalEvents` | `VariableId, SourceMs` | Somente mudanças de estado |
| `PeriodTotals` | `VariableId, BucketMs` | Pulsos, tempo ligado, desligado e partidas por bloco de 15 minutos |
| `VariableStates` | `VariableId` | Acumulados de contadores e horímetros, para continuar após fechar o aplicativo |
| `SyncOutbox` | `Id` | Fila do que ainda falta enviar ao banco externo |

Horários em milissegundos Unix, UTC. A chave primária torna a gravação repetível: a mesma leitura nunca entra duas vezes. Totais de hora, dia, turno e mês são somas dos blocos de 15 minutos.

### Qualidade

| Código | Significado |
|---|---|
| 0 | Boa |
| 1 | Relógio da placa incerto |
| 2 | Recebida com atraso |
| 3 / 4 | Abaixo / acima da faixa de 4 a 20 mA |
| 5 | Leitura inválida |
| 6 | Início de uma perda de comunicação, sem valor |

## Banco externo (opcional)

SQL Server, MySQL/MariaDB ou PostgreSQL. **Criar estrutura** pede confirmação, só cria tabelas que faltam e nunca altera ou apaga as existentes.

| Tabela | Chave |
|---|---|
| `insight_variables` | `installation_id, variable_id` |
| `insight_analog_samples` | `installation_id, variable_id, source_ms` |
| `insight_digital_events` | `installation_id, variable_id, source_ms` |
| `insight_period_totals` | `installation_id, variable_id, bucket_ms` |

`installation_id` permite que vários computadores usem o mesmo banco. Exemplo de consulta para outras ferramentas:

```sql
SELECT v.device_name, v.name, s.source_utc, s.value, v.unit
FROM insight_analog_samples s
JOIN insight_variables v ON v.installation_id = s.installation_id AND v.variable_id = s.variable_id
WHERE s.quality = 0
ORDER BY s.source_utc DESC;
```

O histórico passa primeiro pelo `SyncOutbox`, na mesma transação da gravação local. Se o servidor cair, a fila espera no disco e é enviada quando ele voltar, sem duplicar. Cadastros, usuários, dashboards e alarmes ficam sempre no banco local.
