# CodeControl Insight

Aplicativo Windows para cadastrar placas **CodeControl Acquisition 4AI/4DI** (quatro entradas de 4 a 20 mA e quatro digitais), acompanhar as leituras ao vivo, montar dashboards, consultar o histórico e receber alarmes. Funciona sem internet, sem Docker e sem servidor: o broker MQTT e o banco SQLite já estão dentro dele.

> O Insight é um sistema de monitoramento. Ele não substitui dispositivos de proteção nem intertravamentos de segurança. A aquisição funciona enquanto o aplicativo estiver aberto.

## Executar

Requisitos: Windows 10 (1809) ou mais novo, 64 bits, e o [SDK do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run --project src/CodeControl.Insight.Desktop -- --demo   # placas simuladas, banco separado
dotnet run --project src/CodeControl.Insight.Desktop             # uso real
```

- **Visual Studio 2026:** abra `CodeControl.Insight.sln`, defina `CodeControl.Insight.Desktop` como projeto de inicialização e pressione F5.
- **VS Code:** instale a extensão C# Dev Kit, abra a pasta e escolha "Insight (demonstração)" em Executar e Depurar. O VS Code compila e depura, mas não tem editor visual de XAML.

### Primeiro uso com uma placa

1. Crie o administrador na primeira tela.
2. Digite na página da placa o endereço, o usuário e a senha mostrados em **Visão geral**.
3. Em **Dispositivos > Adicionar dispositivo**, escolha a placa encontrada e informe nome e local. As oito entradas são criadas sozinhas.
4. Clique em **Configurar** em cada entrada para definir nome, escala e unidade.

Se o Windows perguntar, permita o acesso em redes privadas. O instalador já cria essa regra.

## Testar

```powershell
dotnet test tests/CodeControl.Insight.Tests
```

| Teste | Como executar |
|---|---|
| Bancos externos | Defina `INSIGHT_TEST_POSTGRES`, `INSIGHT_TEST_MYSQL` e `INSIGHT_TEST_SQLSERVER` como `servidor;porta;banco;usuário;senha`. Sem elas, esses testes não acessam nenhum servidor |
| Longa duração | `$env:INSIGHT_SOAK_MINUTES=480` e `dotnet test tests/CodeControl.Insight.Tests --filter FullyQualifiedName~LongRun` |
| Passeio pelas telas | `dotnet run --project tests/CodeControl.Insight.UiTour -- demo artifacts/telas` abre o aplicativo real, percorre as telas, grava imagens e falha se houver erro |

O GitHub Actions executa tudo isso a cada envio e publica o instalador e as imagens das telas como artefatos. A versão longa é iniciada à mão em Actions > Teste de longa duração.

## Gerar o instalador

Com o [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
dotnet publish src/CodeControl.Insight.Desktop -c Release -r win-x64 --self-contained -o artifacts/app
iscc installer/insight.iss
```

O resultado fica em `artifacts/` e já inclui o .NET. Ele não é assinado: sem um certificado de assinatura de código, o Windows mostra um aviso do SmartScreen na instalação.

## Onde ficam os dados

`%LOCALAPPDATA%\CodeControl\Insight`: banco, backups e logs. A demonstração usa a subpasta `Demo`. Desinstalar não apaga os dados. Senhas de conexão são cifradas pela DPAPI, então só podem ser lidas pelo mesmo usuário do Windows.

## Arquitetura

```
Desktop (WPF, MVVM)
   └─ Infrastructure (montagem, relatórios, segurança do Windows)
        ├─ Communication (broker, cliente MQTT, protocolo, simulador)
        ├─ Persistence (SQLite, bancos externos, migrações)
        ├─ Dashboards (componentes, modelos, editor)
        └─ Application (casos de uso, aquisição, alarmes, histórico)
             └─ Domain (regras puras, sem dependências)
```

As setas apontam sempre para dentro. `Domain` não conhece banco, MQTT nem tela. `Application` declara as interfaces de que precisa em `Abstractions/Ports.cs`, e as camadas de fora as implementam. É a inversão de dependência da arquitetura limpa: trocar o SQLite não muda nenhuma regra de negócio.

### O caminho de uma leitura

1. `InternalBroker` ou `ExternalLink` recebe a mensagem MQTT.
2. `MessageParser` valida o JSON e o transforma em um `TelemetryFrame`.
3. `AcquisitionEngine` processa a fila em uma única tarefa, então não precisa de locks. Converte, conta, avalia alarmes e publica um `VariableSnapshot` imutável.
4. `HistoryWriter` grava em lotes, em outra tarefa.
5. As telas leem `ILiveData` no próprio ritmo. Uma placa rápida não trava a interface.

### Para quem vem do TypeScript

| Aqui | Equivalente aproximado |
|---|---|
| `record` com `init` | Objeto `Readonly<T>`, com igualdade por valor. `x with { A = 1 }` é o `{ ...x, a: 1 }` |
| `interface` + injeção de dependência | Interfaces do NestJS, mas verificadas na compilação e existentes em execução |
| `async Task<T>` | `Promise<T>`. A diferença é que há várias threads de verdade: por isso a fila única da aquisição |
| `CancellationToken` | `AbortSignal` |
| LINQ (`Where`, `Select`) | `filter`, `map`, mas avaliados só quando percorridos |
| `string?` | `string \| null` com `strictNullChecks` |
| ViewModel + `Binding` do XAML | Estado de um componente e o template reativo, em arquivos separados |
| `Directory.Packages.props` | Versões centralizadas de um monorepo |

Bom roteiro de leitura: `Domain/Devices/AnalogSettings.cs`, `Application/Acquisition/VariableRuntime.cs`, `tests/AcquisitionTests.cs` e, por fim, `Desktop/Pages/Devices`.

## Documentação

- [Protocolo MQTT da placa](docs/protocolo-mqtt.md) e [mensagens de exemplo](docs/exemplos)
- [Estrutura do banco de dados](docs/banco-de-dados.md)
- [Licenças de terceiros](docs/licencas-de-terceiros.md)
