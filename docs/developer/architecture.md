# Arquitetura do MPV.NET Media Player

## Propósito

O mpv/libmpv interpreta e reproduz a mídia. O núcleo coordena comandos,
configuração e estado. A interface Windows apresenta esse estado e recebe
as ações do usuário.

## Visão geral

O fluxo começa em [Program.cs](../../src/MpvNet.Windows/Program.cs).
Para investigar falhas, consulte [inicialização](#inicialização),
[entrada de mídia](#entrada-de-mídia) ou [encerramento](#ciclo-de-vida-e-limites-entre-componentes).

## Projetos principais

A solução principal está em `src/MpvNet.sln`. O repositório também contém um exemplo separado de extensão .NET.

| Projeto | Responsabilidade |
| --- | --- |
| `src/MpvNet` | Núcleo, estado do player, configuração, linha de comando, comandos e fluxo de mídia. |
| `src/MpvNet.Windows` | Aplicativo Windows, janela WinForms, janelas auxiliares WPF e integrações nativas do Windows. |
| `src/NGettext.Wpf` | Localização usada pelas janelas WPF. |
| `src/MpvNet.Tests` | Suíte xUnit v3: núcleo, contratos arquiteturais, libmpv e integrações Windows, incluindo testes STA/WinRT. |
| `src/MpvNet.Pacote` | Empacotamento MSIX/WAP para distribuição pela Microsoft Store. |
| `src/MpvNet.Extension/ExampleExtension` | Exemplo de extensão .NET carregável pelo player. |

## Inicialização

No fluxo gráfico:

1. `Program.Main` prepara os diretórios locais, registra a resolução das dependências nativas e inicializa a aplicação e o tema.
2. O programa aplica a política de instância e seleciona o modo de execução.
3. No modo gráfico, `MainForm` cria a janela principal e inicializa `Player` com o HWND da janela.
4. `Player` inicializa libmpv, cria o cliente `mpvnet`, registra eventos e propriedades e inicia os loops de eventos.
5. A janela processa os argumentos e carrega a mídia solicitada.

O modo de saída sem janela, iniciado com `--o=`, inicializa o player diretamente, sem criar `MainForm`.

## Entrada de mídia

As solicitações recebidas pela linha de comando e pela interface convergem no fluxo de carregamento de `Player`. `MediaInputNormalizer` normaliza as entradas; playlists passam por `PlaylistFile.PrepareForPlayback`; em seguida, o player envia os comandos de carregamento ao mpv/libmpv.

## Componentes e pontos de entrada

| Componente | Responsabilidade e arquivos principais |
| --- | --- |
| Inicialização | `src/MpvNet.Windows/Program.cs` prepara o processo; `src/MpvNet/App.cs` carrega configuração e opções da aplicação. |
| Player | `src/MpvNet/Integration/Mpv/Player.cs` e `Player.*.cs` coordenam estado, inicialização, eventos, ciclo de vida e carregamento de mídia. |
| Cliente e API nativa | `src/MpvNet/Integration/Mpv/MpvClient.cs` encapsula o cliente libmpv; `src/MpvNet/Native/LibMpv.cs` declara a API nativa e suas estruturas. |
| Faixas de áudio e legenda | [MpvClient.Tracks.cs](../../src/MpvNet/Integration/Mpv/MpvClient.Tracks.cs) lê as faixas e [Player.Tracks.cs](../../src/MpvNet/Integration/Mpv/Player.Tracks.cs) valida a seleção. |
| Interface Windows | `src/MpvNet.Windows/WinForms/MainForm.cs` mantém o estado da janela; `src/MpvNet.Windows/WinForms/MainForm.*.cs` separa áreas como comandos, menu, drag-and-drop, cursor e tela cheia. |
| Configuração e comandos | `src/MpvNet/Configuration/` contém os contratos do núcleo; `src/MpvNet.Windows/Commands/GuiCommand.cs` atende aos comandos da interface e `src/MpvNet/Command.cs` aos comandos do player. |
| Scripts e extensões | Scripts Lua/JavaScript seguem o layout do mpv; `ExtensionService`, em `src/MpvNet/Services/ExtensionLoader.cs`, carrega extensões .NET da pasta `extensions`. |

## Configuração e compatibilidade

`AppPaths` resolve a [pasta de configuração](configuration.md#ordem-de-resolução-da-pasta-de-configuração)
antes de inicializar o mpv. O motor e a interface compartilham a pasta e mantêm
arquivos de opções separados.

Comandos antigos e adaptadores públicos preservam a compatibilidade com configurações, scripts e extensões existentes.

## Ciclo de vida e limites entre componentes

[Player.Lifecycle.cs](../../src/MpvNet/Integration/Mpv/Player.Lifecycle.cs)
coordena o encerramento dos loops e a liberação dos handles nativos.
Consulte o [ciclo de vida do libmpv](mpv-integration.md#ciclo-de-vida) para
os limites de espera e o tratamento de falhas. `MainForm` gerencia a janela,
os eventos e os recursos da interface.

## Documentação relacionada

- [Execução e isolamento dos testes](../guia-operacional.md#testes-automatizados)
- [Manual do usuário](../manual.md)
- [Guia operacional](../guia-operacional.md)
- [Configuração](configuration.md)
- [Integração com mpv/libmpv](mpv-integration.md)
- [Interface Windows](windows-ui.md)
- [Build e release](build-release.md)
- [Localização](localization.md)
- [Auditoria editorial da documentação](reports/documentation-editorial-audit.md)
