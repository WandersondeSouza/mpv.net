# Guia operacional do MPV.NET Media Player

Execute os comandos na raiz do repositório.

1. [Compilar o player](#build)
2. [Executar os testes](#testes-automatizados)
3. [Gerar e validar os pacotes locais](#gerar-pacotes-locais)
4. [Publicar uma release](#publicar-uma-release)

## Build

Consulte os [requisitos do ambiente](developer/build-release.md#requisitos-principais).

```powershell
dotnet restore .\src\MpvNet.sln
dotnet build .\src\MpvNet.Windows\MpvNet.Windows.csproj
```

Para conferir os projetos e manifestos do Windows:

```powershell
.\src\Tools\validate-windows-baseline.ps1
```

## Validação

### Testes automatizados

Execute a suíte xUnit v3.

```powershell
dotnet run --project .\src\MpvNet.Tests\MpvNet.Tests.csproj --no-restore
```

Se os assets NuGet ainda não existirem, restaure o projeto antes de usar
`--no-restore`. Os testes referenciam o projeto Windows, cujo build normal
prepara dependências nativas e catálogos. `/p:EnsureBuildAssets=false` apenas
pula essa preparação; exige assets válidos já disponíveis para testes que os usam.

<details>
<summary>Preparação das dependências, cobertura e isolamento</summary>

Depois do build, o projeto de testes copia da saída efetiva do projeto Windows
as DLLs `libmpv-2.dll`, `libmpv-2-v3.dll`, `libmpvnet.dll` e `MediaInfo.dll`, os
metadados de libmpv, os catálogos `Locale` e `Scripts/osc.lua`. A origem é resolvida
pelo MSBuild para a configuração e plataforma atuais. Isso permite iniciar a
cópia de `mpvnet.exe` da pasta de testes sem depender de uma execução anterior
ou de cópias manuais das DLLs; a ausência da libmpv normal interrompe o build.

`Program.cs` conserva casos de comportamento existente; a cobertura adicional
fica nos arquivos por área, como `ApplicationPathTests.cs`, `MediaInputTests.cs`,
`NativePlaylistTitleTests.cs`, `LocalizationExpansionTests.cs`,
`GitHubReleaseClientTests.cs`, `GitHubReleaseMetadataTests.cs`,
`AudioArtworkTests.cs` e `TitleBarFullscreenButtonTests.cs`. Consulte a
suíte completa antes de escolher onde acrescentar uma regressão. O runner
configurado em `AssemblyInfo.cs` executa sem paralelismo; evite também builds
concorrentes sobre a mesma saída.

`StartupLocalizationTests.cs` inicia o executável com configuração isolada e
consulta `osd-msg1` pela IPC nativa do mpv. A cobertura inclui os 20 idiomas,
idioma salvo, aliases, fallback, último argumento `--language` e preservação da
mensagem personalizada em `mpv.conf` e na linha de comando.

`TestEnvironment.cs` define `MPVNET_LOCAL_APPDATA` para `test-runtime` na pasta
do executável de testes se não houver override explícito. Isso isola os dados
do player. O comando da solução `dotnet test src\MpvNet.sln` não substitui esse
fluxo, pois a solução também contém o projeto WAP.

</details>

<details>
<summary>Validação manual, Store, localização e cache</summary>

### Limites das evidências

Build e validação de pacote não comprovam o comportamento em todas as máquinas
nem a aprovação da Microsoft Store. Registre apenas as verificações realmente
executadas e identifique o pacote e o ambiente usados.

Para mudanças de interface ou integração com libmpv, confira reprodução de
arquivo local e stream, playlist, pasta com mídia, arrastar e soltar, menu de
contexto, tela cheia, áudio, legendas, atalhos e encerramento. Valide assinatura,
instalação e certificação do pacote da Store quando esse fluxo for alterado.

Para mudanças de localização, execute também `python lang/test-language-expansion.py`
e `src/Tools/test-localization-package.ps1`.
O inventário, as regras RTL/regionais e os resultados da expansão estão em
[Localização](developer/localization.md). O pacote deve conter todos os 19
catálogos; inglês usa o texto-fonte. Uma compilação ou um MSIX local sem
assinatura não comprova instalação, atualização nem certificação da Store.

### Cache automático: validação e medições

Mudanças no cache exigem `NetworkCachePolicyTests`, `NetworkCacheSessionTests`,
`NetworkCacheNativeTests`, regressões de playlist/recovery e a suíte completa.
Os testes usam a libmpv preparada pelo build; confirme sua revisão efetiva.
HTTP loopback real e resultados simulados de yt-dlp não comprovam reprodução
em serviços externos. Os limites, a migração, a validação visual e as medições
locais estão na [documentação da política](developer/mpv-integration.md#cache-automático-por-item)
e nos [registros de validação](developer/mpv-integration.md#registros-de-validação).

Compare cenários equivalentes antes/depois e registre tempo de início,
quantidade/duração de buffering, bitrate/taxa de entrada quando disponíveis,
RAM/CPU e recuperação; para lives, meça atraso separadamente. As amostras
sintéticas curtas registradas não substituem sessão prolongada 1080p/4K,
transporte HLS/DASH/RTSP/RTMP, YouTube e o checklist manual acima. Uma etapa
com build/testes aprovados pode manter essas validações externas pendentes,
identificando o ambiente e sem prometer ganho de desempenho não medido.

### Comparar versões do yt-dlp

Use o mesmo build Windows e a mesma revisão do libmpv em todas as execuções.
No PowerShell, a partir da pasta que contém `mpvnet.exe` e `mpvnet.com`, crie
um perfil e um cache exclusivos para o ensaio.

```powershell
$ensaio = Join-Path $env:TEMP ("mpvnet-ytdlp-" + [guid]::NewGuid().ToString("N"))
$env:MPVNET_LOCAL_APPDATA = Join-Path $ensaio "dados"
$perfil = New-Item -ItemType Directory -Path (Join-Path $ensaio "perfil")
.\mpvnet.com --diagnose-components
.\mpvnet.com "--config-dir=$($perfil.FullName)"
```

1. No primeiro arranque, abra um arquivo local ou uma URL HTTP de mídia direta
   durante a instalação. Quando yt-dlp e Deno aparecerem em
   `dados/mpv.net/Component/current`, abra uma página pública de vídeo. Confirme
   que a extração pode iniciar enquanto o FFmpeg ainda está sendo preparado.
2. Feche a janela e execute `.\mpvnet.com --update-yt-dlp` duas vezes. Registre
   a tag, a versão do executável e `sha256=match` de
   `--diagnose-components` antes e depois. Com a mesma release, confirme que a
   segunda consulta preserva a data do último download. Para validar o upgrade
   real, repita com uma cópia de cache gerenciado que tenha uma nightly anterior
   e seu manifesto original. Confirme a troca do par executável e manifesto.
3. Baixe duas nightlies identificadas dos
   [releases oficiais](https://github.com/yt-dlp/yt-dlp-nightly-builds/releases)
   e confira os SHA-256 publicados. Em sessões novas, selecione cada cópia
   através de `ytdl_path=<caminho absoluto>` em
   `perfil/script-opts/ytdl_hook.conf`. Use o mesmo Deno, libmpv e opções do
   player. Confirme a cópia efetiva pelo log de depuração do hook, quando
   disponível. Remova esse arquivo do perfil de ensaio para retestar a
   resolução automática.
4. Para cada versão, abra um VOD do YouTube, um link com `v=` e `list=`, o
   mesmo link com `--ytdl-raw-options=no-playlist=`, uma live pública, uma
   página pública de outro provedor e uma URL direta de mídia. Registre avanço
   da reprodução, presença de faixas, item inicial e contagem da playlist.
   Verifique próximo e anterior na playlist expandida.

Registre a data e se cada falha ocorreu na extração, no transporte ou após abrir
a mídia. Separe respostas do provedor, como login ou indisponibilidade, de falhas
obtidas com fixtures locais. Retire `MPVNET_LOCAL_APPDATA` do ambiente de teste
ao concluir ou feche o terminal dedicado ao ensaio.

</details>

## Gerar pacotes locais

Para gerar o ZIP portátil e o instalador sem publicar no GitHub:

```powershell
powershell -ExecutionPolicy Bypass -File .\src\Tools\build-release-package.ps1 .\src .\artifacts\release -SkipGitHubRelease
```

Para gerar somente o ZIP portátil:

```powershell
powershell -ExecutionPolicy Bypass -File .\src\Tools\generate-portable-zip.ps1 -SourceDir .\src -OutputRootDir .\artifacts\release
```

Para gerar somente o instalador:

```powershell
powershell -ExecutionPolicy Bypass -File .\src\Tools\generate-installer-exe.ps1 -SourceDir .\src -OutputRootDir .\artifacts\release
```

Esses scripts validam o conteúdo gerado. Veja também a
[validação de dependências e conteúdo](#dependências-nativas).
Use `-EnableFileLogging` para gerar [pacotes de suporte](logging.md#gerar-zip-e-instalador-para-teste)
fora da release pública.

## Publicar uma release

Defina a versão pública pelo script oficial para sincronizar os arquivos de versão.

```powershell
$VersaoPublica = Read-Host 'Informe a versão pública'
.\src\Tools\set-release-version.ps1 -Version $VersaoPublica
```

Gere e valide os pacotes localmente. Antes de executar o workflow
[release-packages.yml](../.github/workflows/release-packages.yml), confira a
branch, as notas e os arquivos da release. Para a Microsoft Store, siga o
[fluxo de empacotamento MSIX](developer/build-release.md#empacotamento-microsoft-store).

O script `publish-emergency-release.ps1` faz mais que gerar pacotes locais: ele
atualiza a versão, cria um commit, envia a branch ao GitHub e inicia o workflow
de release. Execute-o somente quando a publicação estiver planejada e a árvore
Git estiver limpa.

## Dependências nativas

A distribuição x64 precisa das duas variantes de libmpv. A DLL normal é o
fallback obrigatório.

O build prepara as dependências necessárias automaticamente. Para prepará-las manualmente:

```powershell
.\src\Tools\prepare-native-dependencies.ps1 -SourceDir .\src -TargetDir .\src\MpvNet.Windows\bin\Release\win-x64
```

Para validar uma pasta de publicação Release:

```powershell
.\src\Tools\validate-native-dependencies.ps1 -Path .\src\MpvNet.Windows\bin\Release\win-x64\publish
.\src\Tools\validate-package-contents.ps1 -Path .\src\MpvNet.Windows\bin\Release\win-x64\publish
```

Os validadores também aceitam arquivos de pacote. Consulte os parâmetros de
`validate-native-dependencies.ps1` e `validate-package-contents.ps1` para validar
um ZIP ou pacote da Store.

## Modo portátil

Use a [estrutura portátil](CONFIGURACAO.md#estrutura-portátil) para organizar
configurações, scripts e opções. O ZIP não registra associações no Windows.
No Explorador de Arquivos, use **Abrir com** para selecionar o `mpvnet.exe`
extraído. Veja como o instalador desktop e o MSIX tratam
[associações e tipos de arquivo](manual.md#extensões-e-associações-de-arquivos).

## Diagnóstico de caminhos

```powershell
mpvnet.exe --diagnose-paths
mpvnet.exe --diagnose-paths --config-dir="C:\Meu perfil MPV"
mpvnet.exe --diagnose-components
```

As duas chamadas com `--diagnose-paths` não criam diretórios nem iniciam downloads.
`--diagnose-components` também não baixa componentes e faz sondagens de versão. Confira a
origem da configuração e as raízes de cache, capas, componentes, temporários, logs,
DLLs e recursos. A matriz de portátil/instalado/Store está em
[Configuração técnica](developer/configuration.md). Em Store, arquivos graváveis
pertencem à raiz privada de dados, não ao diretório instalado em WindowsApps.

Ao validar o expurgo, use `MPVNET_LOCAL_APPDATA` com uma raiz de teste. Conte
arquivos e bytes em `Temp`, `Artwork` e `Cache` durante a reprodução e depois
do fechamento. Confira uma segunda instância simultânea e a abertura após
encerramento forçado. O prazo das sessões abandonadas e a retenção das capas
estão em [Limpeza de estado descartável](developer/configuration.md#limpeza-de-estado-descartável)
e [Controles de mídia do Windows](developer/windows-ui.md#controles-de-mídia-do-windows).

## Contribuir

- Preserve a compatibilidade com mpv/libmpv e com os arquivos de configuração existentes.
- Prefira mudanças pequenas e atualize a documentação quando o comportamento mudar.
- Consulte a documentação técnica da área antes de alterar build, configuração,
  interface ou integração com libmpv.

## Referências

- [Manual do usuário](manual.md)
- [Logs](logging.md)
- [Build e release](developer/build-release.md)
- [Arquitetura](developer/architecture.md)
- [Configuração](developer/configuration.md)
- [Integração com mpv/libmpv](developer/mpv-integration.md)

## Publicar a documentação

O workflow `documentation.yml` gera as páginas HTML a partir dos Markdown
rastreados e publica no GitHub Pages após alterações na `master`.
A geração verifica os destinos e as âncoras das páginas publicadas.
Para conferir localmente, execute na raiz do repositório:

```powershell
python -m pip install markdown-it-py==4.2.0
python tools/documentation/build.py "$env:TEMP\mpvnet-docs-preview"
```

Use uma pasta nova ou vazia e abra o `index.html` gerado.

## Manutenção deste guia

Atualize este documento quando os comandos ou scripts operacionais mudarem.
Mantenha aqui o fluxo resumido e deixe detalhes técnicos em `docs/developer/`.
