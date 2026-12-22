# Componentes de terceiros

O CodeControl Insight usa apenas componentes gratuitos que permitem uso comercial. Ao distribuir o aplicativo, mantenha este arquivo junto dele.

| Componente | Uso | Licença |
|---|---|---|
| .NET, WPF, Entity Framework Core, Microsoft.Extensions | Plataforma | MIT |
| CommunityToolkit.Mvvm | Padrão MVVM | MIT |
| MQTTnet | Broker e cliente MQTT | MIT |
| LiveCharts2, SkiaSharp, HarfBuzzSharp | Gráficos | MIT |
| OpenTK, GLWpfControl | Dependências dos gráficos | MIT |
| SQLite | Banco local | Domínio público |
| SQLitePCLRaw | Acesso ao SQLite | Apache 2.0 |
| Microsoft.Data.SqlClient | SQL Server | MIT; a biblioteca nativa SNI tem licença de redistribuição da Microsoft |
| MySqlConnector | MySQL e MariaDB | MIT |
| Npgsql | PostgreSQL | PostgreSQL License |
| ClosedXML, Open XML SDK, ExcelNumberFormat, RBush | Exportação para Excel | MIT |
| SixLabors.Fonts 1.0.0 | Dependência do ClosedXML | Apache 2.0 |
| PDFsharp e MigraDoc 6.2.4 | Exportação para PDF | MIT |
| Serilog | Registros de diagnóstico | Apache 2.0 |

Somente para desenvolvimento, sem distribuição: xUnit (Apache 2.0), Microsoft.NET.Test.Sdk (MIT) e Inno Setup. O texto da licença do Inno Setup permite uso comercial, mas o autor pede que empresas comprem uma licença (jrsoftware.org). Decida isso antes de vender o produto; WiX e MSIX são alternativas.

## Versões travadas

- **PDFsharp-MigraDoc** fica na série 6.2. A partir da 6.5 a licença gratuita passou a ser AGPL, incompatível com um produto de código fechado.
- **SixLabors.Fonts** fica na série 1.x, trazida pelo ClosedXML. As versões 2 em diante exigem licença comercial em alguns casos.

Confira as licenças ao atualizar qualquer pacote em `Directory.Packages.props`.
