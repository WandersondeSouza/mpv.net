# Configuração do MPV.NET Media Player

A pasta ativa reúne os arquivos do mpv e do frontend. O `AppPaths`
resolve os caminhos de configuração e de dados.

## Tópicos

- [Pasta de configuração e precedência](#ordem-de-resolução-da-pasta-de-configuração)
- [Arquivos e caminhos de dados](#arquivos-principais)
- [Componentes baixados pelo player](#componentes-auxiliares-de-runtime)
- [Opções do mpv.net](#mpvnetconf)
- [Atalhos e migrações](#inputconf)
- [Opções iniciais da linha de comando](#opções-iniciais-da-linha-de-comando)

<a name="objetivo"></a>

## Visão geral

O mpv.net preserva o modelo de configuração do mpv: arquivos de texto, uma pasta previsível e suporte a scripts.

A resolução está em [Folder.cs](../../src/MpvNet/Infrastructure/Folder.cs).
Os principais consumidores são:

- `src/MpvNet/Integration/Mpv/Player.cs`;
- `src/MpvNet/App.cs`;
- `src/MpvNet/Configuration/InputConf.cs`;
- `src/MpvNet/Configuration/Settings.cs`;
- `src/MpvNet.Windows/UI/Theme.cs`;
- `src/MpvNet.Windows/UI/GlobalHotkey.cs`.

## Ordem de resolução da pasta de configuração

`Player.ConfigFolder` usa a resolução de `AppPaths` nesta ordem.

1. `--config-dir`, quando informado (a última ocorrência prevalece);
2. variável de ambiente `MPVNET_HOME`, quando aponta para um diretório existente;
3. pasta `portable_config`, se existir ao lado do executável e o processo não tiver identidade MSIX;
4. diretório padrão de `AppPaths`, criado automaticamente na inicialização. Em instalações comuns, é `%LOCALAPPDATA%\mpv.net`.

A seleção ocorre uma vez por player, antes da leitura do frontend e da criação
do libmpv. `mpv.conf`, `mpvnet.conf`, atalhos, tema e settings usam a mesma raiz;
uma pasta explícita ausente é criada na inicialização normal. Um caminho relativo
de `--config-dir` usa o diretório de lançamento capturado no início, preservando
a semântica da CLI. Variáveis de ambiente próprias do app aceitam aspas e
expansão de `%VAR%`; valores relativos usam a pasta do executável. Todos os
caminhos selecionados são absolutos. `MPVNET_HOME` inválido ou inexistente
continua permitindo fallback, sem migração ou cópia automática de configurações.

## Arquivos principais

| Arquivo | Origem no código | Função |
| --- | --- | --- |
| `mpv.conf` | `Player.ConfPath` | Opções do mpv e algumas opções processadas por `Player.ProcessProperty`. |
| `mpvnet.conf` | `App.ConfPath` | Opções específicas do frontend mpv.net. |
| `input.conf` | `App.InputConf` | Atalhos, comandos e menu. |
| `menu.conf` | `App.EnsureInitialSelectMenuConf()` | Menu OSD do `select.lua` com rótulos localizados por idioma. |
| `settings.xml` | `SettingsManager.SettingsFile` | Preferências persistidas pelo mpv.net. |
| `theme.conf` | `Theme.Init()` | Tema visual customizado. |
| `global-input.conf` | `GlobalHotkey` | Hotkeys globais. |

Pastas:

| Pasta | Função |
| --- | --- |
| `scripts` | Scripts Lua/JavaScript do mpv. |
| `script-opts` | Configuração dos scripts. |
| `extensions` | Extensões .NET carregadas pelo mpv.net. |

Cache e logs:

| Pasta | Função |
| --- | --- |
| `AppPaths.Cache` | Cache nativo do mpv para demuxer, ICC e shaders. A libmpv controla a remoção do cache de rede em disco conforme as opções nativas. |
| `AppPaths.Components\current` | Geração válida atual dos componentes auxiliares baixados e seus manifestos. |
| `AppPaths.Components\staging` | Gerações temporárias e downloads parciais. As gerações são descartadas ao concluir, falhar ou cancelar. Parciais válidos podem permanecer para retomada. |
| `AppPaths.Components` | Local legado: continua sendo lido como fallback até uma atualização válida migrar os arquivos para `current`. |
| `AppPaths.Temp` | Pastas de sessão do frontend, com playlists intermediárias, relatórios e imagens temporárias. |
| `AppPaths.Artwork` | Cache persistente de capas baixadas e fotos verificadas. |
| `AppPaths.Logs` | Erros e logs detalhados somente quando o build é gerado com `EnableFileLogging=true`. |

Esses diretórios são centralizados em `AppPaths` e criados no início da
aplicação; a pasta `Logs` só é criada em builds com logging habilitado.
Em instalações comuns, `AppPaths.LocalAppData` é `%LOCALAPPDATA%`;
no pacote MSIX da Microsoft Store, é
`%LOCALAPPDATA%\Packages\<PackageFamilyName>\LocalCache\Local`. `AppPaths.LocalRoot`
acrescenta `mpv.net` a essa raiz. A variável `MPVNET_LOCAL_APPDATA` pode definir
outra raiz nos dois casos. Essa resolução mantém os caminhos do bootstrap na
pasta física do pacote, sem depender da virtualização do AppData.
Uma raiz que já contenha `Packages\<PackageFamilyName>\LocalCache\Local` não
recebe esse sufixo novamente. O pacote instalado nunca usa `portable_config`
automaticamente: seu payload é somente leitura. O modo portátil mantém somente
a configuração em `portable_config`; caches, componentes, logs e temporários
continuam no perfil local, salvo override explícito de `MPVNET_LOCAL_APPDATA`.

| Objeto | Portátil | Instalado sem pacote | MSIX/Store |
| --- | --- | --- | --- |
| Configuração padrão | `portable_config` existente | `%LOCALAPPDATA%\mpv.net` | `Packages\<família>\LocalCache\Local\mpv.net` |
| Cache, componentes, temporários e logs | Raiz de dados local | Raiz de dados local | Raiz privada do pacote |
| libmpv normal/v3, MediaInfo, Locale e scripts do app | Ao lado do executável | Pasta instalada | Payload do pacote, somente leitura |

`mpvnet.exe --diagnose-paths` informa os caminhos de configuração, settings,
cache, componentes, DLLs e recursos sem criar diretórios nem baixar arquivos.
Aceita também `--config-dir=...`. Não afirma que uma pasta é gravável: a escrita
é validada somente durante a operação normal. `--diagnose-components` acrescenta
a origem efetiva dos binários e suas validações. Esse modo segue a preparação
normal dos diretórios locais.
O relatório de caminhos descreve os padrões do aplicativo antes de inicializar o
mpv; overrides nativos como `--input-conf` e `--demuxer-cache-dir` são aplicados
pelo mpv e continuam prevalecendo sobre esses padrões.

## Componentes auxiliares de runtime

Os componentes auxiliares de runtime `ffmpeg.exe`, `ffplay.exe`, `ffprobe.exe`,
`yt-dlp.exe` e `deno.exe` não dependem do diretório de trabalho. A resolução
preserva a política histórica de preferir o cache validado e segue esta ordem:

1. `%LOCALAPPDATA%\mpv.net\Component\current`;
2. cache legado `%LOCALAPPDATA%\mpv.net\Component`;
3. pasta de `mpvnet.exe` (`AppContext.BaseDirectory`);
4. `PATH` do processo, apenas como último fallback.

MediaInfo é uma dependência preparada no build: sua DLL válida junto do
executável tem prioridade sobre cópias antigas no cache. Os fallbacks legados
continuam disponíveis quando a DLL empacotada está ausente ou inválida. O libmpv
normal/v3 continua sendo escolhido pelo carregador nativo na pasta do aplicativo.
Entradas do PATH são comparadas como diretórios completos, normalizando aspas,
variáveis, separadores finais e caixa; entradas relativas ou inválidas são
ignoradas na resolução dos componentes. O diretório atual não é um fallback.

Cada candidato precisa existir e é convertido para um caminho absoluto. Os cinco
executáveis baixados também precisam ser arquivos PE x64 não vazios. Arquivos
HTML, truncados, x86 ou corrompidos são rejeitados. Nomes de componentes
inválidos não geram caminhos alternativos. Manifestos JSON ilegíveis são
preservados para diagnóstico e tratados como cache inválido até uma atualização
concluída.

O `yt-dlp.exe` resolvido é informado ao hook por
`script-opts=ytdl_hook-ytdl_path=<caminho>`, após `mpv_initialize` e antes de
carregar mídia. A lista efetiva é lida como mapa nativo, sem reinterpretar a
sintaxe do mpv; `change-list append` recebe somente essa chave e seu valor
literal em um único argumento, preservando vírgulas e Unicode. Valores explícitos em CLI, `mpv.conf`, perfis ou
`script-opts/ytdl_hook.conf` (`ytdl_path=...`) têm precedência, inclusive um valor
vazio. Uma alteração ou remoção em runtime encerra a atualização automática
dessa chave. `ytdl-path` não é uma opção nativa suportada; configurações que
seguiram essa orientação antiga devem usar uma das formas acima. O player não
reescreve arquivos de configuração existentes. O processo prepara `current`,
cache legado e pasta do aplicativo no início de seu `PATH`, nessa ordem, sem
duplicar entradas e sem alterar o PATH persistente do Windows. Assim os
subprocessos também encontram FFmpeg/FFprobe/Deno nos fallbacks previstos pelo
resolvedor, mesmo quando `current` existe mas ainda está incompleto.

As atualizações são preparadas em `staging`. Antes de promover os arquivos para
`current`, o aplicativo valida HTTPS, host permitido, tamanho, SHA-256 publicado
pelo GitHub, os caminhos do ZIP e a arquitetura PE x64. O yt-dlp validado
também precisa responder a `--ignore-config --version` dentro de cinco segundos.
Cada download prepara arquivos e manifesto no mesmo diretório temporário antes
de aplicá-los ao staging. Uma falha na aplicação restaura a unidade anterior.
Se a restauração falhar, o staging da fase é descartado. Os três executáveis do
FFmpeg formam uma unidade com `ffmpeg-bundle.json`.

Nas inicializações seguintes, um fingerprint inalterado evita reler o arquivo
inteiro. Se o tamanho ou a data mudar, o aplicativo recalcula o SHA-256 completo
e compara o resultado com o manifesto. Downloads antigos sem fingerprint também
passam por hash completo antes da atualização do manifesto. Esse atalho reduz a
leitura de disco; `--diagnose-components` continua recalculando todos os hashes
para o diagnóstico completo.

Um mutex nomeado por usuário impede duas instâncias de alterarem o cache ao
mesmo tempo. Uma thread dedicada o libera, e o bloqueio pode ser recuperado se
uma instância terminar inesperadamente. Os manifestos `yt-dlp.exe.json` e
`deno.exe.json` ficam ao lado dos binários e registram nome do asset, tag da
release, hash, URL, data, tamanho, arquitetura e fingerprint. Downloads novos
do yt-dlp também gravam a versão retornada pelo próprio executável.

Na inicialização, o intervalo de consulta é de 24 horas para yt-dlp e 20 dias
para Deno e FFmpeg. A contagem usa o download validado (`LastCheckedUtc`) ou a
última confirmação de release inalterada (`LastReleaseCheckUtc`), o que for mais
recente. Se o digest publicado for o mesmo e o SHA-256 local conferir, o
bootstrap atualiza a data da consulta e registra a tag da release quando
disponível. A data do último download permanece a mesma.

O bootstrap começa em segundo plano após a exibição da janela. Ele promove as
atualizações de yt-dlp e Deno antes de consultar ou baixar o FFmpeg e então
atualiza o caminho automático `ytdl_hook-ytdl_path` para os próximos itens.
Configurações explícitas têm prioridade. Se o FFmpeg falhar ou for cancelado
depois disso, a fase online já está ativa. Uma URL que depender de yt-dlp e for
aberta antes dessa primeira promoção pode precisar ser aberta novamente.

O download retomável usado pelo bootstrap tem limite total de duas horas,
timeout de 60 segundos sem progresso e até três tentativas para falhas
transitórias. Respostas HTTP 403/429 não geram repetição imediata. A consulta de
metadados da release tem limite de 30 segundos e 4 MiB, conferido tanto no
Content-Length quanto durante a leitura. O contrato exige a lista `assets` e
rejeita JSON inválido, lista nula ou entradas nulas. Metadados e downloads usam
a mesma validação de destinos HTTPS e até cinco redirecionamentos. Esses
limites são distintos do download simples legado de 10 minutos.

`GitHubReleaseMetadataClient` separa a política de consulta do download binário
e recebe o transporte HTTP e o relógio para testes. As consultas são
serializadas. HTTP 403/429 ou `x-ratelimit-remaining=0` estabelecem uma pausa
compartilhada entre as consultas de metadados no processo. O prazo considera
`Retry-After` em segundos ou data e, com a cota esgotada, `x-ratelimit-reset`;
se ambos forem válidos, prevalece o mais distante. Sem um prazo futuro válido,
a pausa é de um minuto. Durante a pausa, novas consultas falham imediatamente
sem acessar a rede nem manter o bootstrap esperando. Não há repetição
automática ao expirar o prazo; uma nova solicitação pode consultar novamente.
A pausa vale para o processo atual e a geração ativa continua disponível.

Transferências parciais ficam em `Component\staging\downloads`, identificadas
pela URL e pelo SHA-256 publicado. Cancelamento, timeout e falhas transitórias
preservam esse parcial para retomada; o staging da geração é descartado. A
retomada usa HTTP Range e valida tamanho/Content-Range; se o servidor responder
com o arquivo inteiro, a transferência reinicia sem concatenar os conteúdos.
O hash completo continua obrigatório antes da ativação. Parciais sem alteração
há sete dias são removidos durante o bootstrap.

Ao fechar o aplicativo, o bootstrap é cancelado e a saída aguarda a limpeza do
staging da geração e a liberação do mutex. O cancelamento aparece apenas no
diagnóstico (`Debug`).
Timeout e falhas de transporte são registrados como erros, com limite e bytes
recebidos quando aplicável. A fase em andamento conserva a geração ativa;
componentes ausentes ou vencidos podem ser atualizados na próxima inicialização.

O `yt-dlp.exe` vem do canal nightly oficial
[`yt-dlp/yt-dlp-nightly-builds`](https://github.com/yt-dlp/yt-dlp-nightly-builds):
o projeto recomenda esse canal para uso regular, e o executável Windows x64
inclui os scripts EJS. Para resolver os desafios JavaScript atuais do YouTube,
o bootstrap também baixa o runtime `deno.exe`
x64 (Deno 2.3 ou posterior) e o coloca na mesma geração do cache. O Deno fica
no `PATH` do processo e é encontrado pelo `yt-dlp` sem alterar o `ytdl_hook-ytdl_path`
configurado pelo usuário. O MPV.NET não habilita `--remote-components` para
baixar scripts EJS de fontes externas sem uma configuração explícita.

O bundle `ffmpeg-master-latest-win64-gpl.zip` vem do repositório oficial
[`yt-dlp/FFmpeg-Builds`](https://github.com/yt-dlp/FFmpeg-Builds), que publica
builds estáticos do FFmpeg para uso com yt-dlp. O sufixo `win64-gpl` seleciona
o pacote Windows x64 GPL. FFmpeg e FFprobe atendem operações de mesclagem e
pós-processamento do yt-dlp. O FFplay é mantido como componente do bundle e
sondado no diagnóstico; o frontend não o usa para reproduzir. A reprodução do
mpv usa as bibliotecas integradas ao libmpv, e o hook consegue entregar faixas
separadas sem executar `ffmpeg.exe` para mesclá-las. Esse download não substitui
as bibliotecas FFmpeg do libmpv nem precisa usar a mesma revisão delas.

Para conferir os componentes sem iniciar downloads, execute o comando abaixo.
A inicialização prepara os diretórios locais antes das sondagens.

```powershell
mpvnet.exe --diagnose-components
```

O comando informa a origem, caminho absoluto, versão e resultado da validação.
Use `mpvnet.com --update-yt-dlp` no terminal para consultar imediatamente a
nightly oficial e atualizar apenas o yt-dlp gerenciado. Esse comando usa o
mesmo mutex, a mesma verificação de integridade e o mesmo cache do bootstrap.
Informa se atualizou, se a versão gerenciada já estava atual ou se houve
falha. O executável retorna código 0 nos dois primeiros casos e 1 na falha.

`mpvnet.com` continua podendo ser resolvido e verificado quando vem junto do
pacote, mas não é baixado pelo bootstrap nem iniciado pelo frontend, pois não há
consumidor de runtime que justifique sua execução.

Para scripts como `thumbfast`, use `portable_config/scripts` e
`portable_config/script-opts` no pacote portátil. O mpv.net v7 oferece suporte
direto ao `thumbfast`; configure `mpv_path` para um `mpv.exe` separado apenas
como fallback para versões antigas ou casos específicos documentados pelo
próprio script.

O `mpv.conf` inicial não cria perfis IPTV. Quando a política automática
está habilitada, os hooks de carregamento aplicam as opções locais por item,
com precedência para as opções explícitas do mpv. Veja
[Cache automático por item](mpv-integration.md#cache-automático-por-item).

## `mpv.conf`

Arquivo de opções do mpv.

Além de ser lido pelo mpv, o mpv.net também processa algumas opções em `Player.ProcessProperty`, incluindo:

- `autofit`;
- `autofit-smaller`;
- `autofit-larger`;
- `border`;
- `fs` / `fullscreen`;
- `gpu-api`;
- `keepaspect-window`;
- `screen`;
- `snap-window`;
- `taskbar-progress`;
- `vo`;
- `window-maximized`;
- `window-minimized`;
- `title-bar`.

Cuidados:

- preservar sintaxe compatível com mpv;
- evitar mudar o parser sem validar arquivos antigos;
- lembrar que linhas sem `=` podem ser interpretadas como `=yes` quando o nome é simples.

## `mpvnet.conf`

Arquivo de opções específicas do mpv.net, processado por `App.ProcessProperty`.

Opções reconhecidas pelo mpv.net:

| Opção | Valor padrão no código | Função |
| --- | --- | --- |
| `auto-load-folder` | `no` | Controla carregamento automático da pasta. |
| `automatic-network-cache` | `yes` | Único toggle automático, em **Cache** no editor. Aplica a política resiliente por item; `no` deixa as opções nativas do mpv sob controle do usuário. Mudanças valem na próxima carga. |
| `audio-artwork-cache` | `yes` | Em **Áudio** no editor. Reutiliza o cache de capas entre sessões. Com `no`, usa uma pasta temporária por instância. A mudança exige reiniciar. |
| `audio-artwork-online` | `yes` | Em **Áudio** no editor. Autoriza buscar capas de álbum e fotos verificadas de artista para áudio local. `no` impede consultas de capas e permite reutilizar imagens do cache ativo. |
| `audio-artwork-prefer-online` | `no` | Prefere capa de álbum online ou em cache à arte selecionada automaticamente pelo mpv. A preferência respeita escolhas explícitas do mpv. `audio-artwork-online` controla o acesso à rede. |
| `autofit-audio` | `70%` | Tamanho de janela para áudio. |
| `autofit-image` | `80%` | Tamanho de janela para imagem. |
| `dark-mode` | `always` | Modo escuro/claro. |
| `dark-theme` | `dark` | Tema escuro. |
| `debug-mode` | `no` na build padrão, `yes` com `EnableFileLogging=true` | Ativa o diagnóstico em runtime; `MpvNet-debug.log` e verbose automático do yt-dlp exigem também `EnableFileLogging=true` na compilação. |
| `language` | Idioma do Windows quando suportado, com fallback para inglês | Idioma da interface. Um valor informado tem precedência na inicialização. |
| `light-theme` | `light` | Tema claro. |
| `media-info` | `yes` | Ativa ou desativa as informações de mídia. |
| `menu-syntax` | `#menu:` | Define a sintaxe de menu reconhecida em `input.conf`. |
| `network-cache-profile` | alias legado | Aceita `off` → desativado; `low-latency`/`balanced`/`resilient` e inválidos → ativado. Não seleciona mais um perfil de cache. |
| `minimum-aspect-ratio` | `0` | Limite de proporção para vídeo. |
| `minimum-aspect-ratio-audio` | `0` | Limite de proporção para áudio. |
| `process-instance` | `single` | Controle de instância: single/queue/multi. |
| `queue` | `no` | Modo fila. |
| `recent-count` | `15` | Quantidade de recentes. |
| `save-network-urls-in-recent` | `no` | Permite salvar URLs de rede na lista de arquivos recentes. Exclui URLs com credenciais na autoridade, parâmetros sensíveis reconhecidos ou fragmentos. A lista é armazenada em texto legível em `settings.xml`. |
| `remember-audio-device` | `yes` | Persiste dispositivo de áudio. |
| `remember-volume` | `yes` | Persiste volume/mute. |
| `remember-window-position` | `no` | Persiste posição da janela. |
| `start-size` | `height-session` | Tamanho inicial da janela. |

`NetworkCacheConfiguration.Migrate` normaliza o formato antigo somente em memória
na leitura do aplicativo e do editor. No arquivo antigo, `off` ou um toggle
`no` mantêm a política desligada, independentemente da ordem das duas chaves.
Sem legado, o toggle novo prevalece normalmente. CLI é aplicada depois do
arquivo; aliases na CLI seguem a ordem dos argumentos. `NetworkCacheProfile`
permanece como fachada para consumidores internos, enquanto a política consulta
exclusivamente `AutomaticNetworkCache`.

A primeira gravação de uma alteração no editor remove o legado e faz backup em
`mpvnet.conf.network-cache.backup` antes da escrita atômica de `mpvnet.conf`.
Abrir/fechar o editor sem alterações não regrava nem cria backup. Comentários e
opções não relacionados continuam no fluxo de preservação existente. `yes`, por
ser o padrão, pode ser omitido na gravação. A migração não toca `mpv.conf`,
`input.conf` nem os diretórios de configuração. Limites, precedência e fallback
estão em [Cache automático por item](mpv-integration.md#cache-automático-por-item).

`App.Init()` registra como erro cada opção desconhecida encontrada no arquivo.

As opções de capas também aceitam override na linha de comando. O cache
persistente usa `AppPaths.LocalRoot/Artwork`, com a mesma resolução de dados
portátil/instalado/MSIX. O cache por sessão usa uma subpasta exclusiva em
`AppPaths.Temp` e a remove no fechamento normal. Após uma interrupção, os
arquivos restantes seguem a limpeza de temporários de três dias. Veja
[Capas durante a reprodução de áudio](../manual.md#capas-durante-a-reprodução-de-áudio)
para prioridade, privacidade e escolha de imagem local.

`language` define a interface. Um `alang` não vazio pode influenciar
essa seleção, conforme [Localização](localization.md#interface-áudio-e-legenda).
Para controlar áudio e legendas, use as opções nativas do mpv.

| Opção | Arquivo | Função |
| --- | --- | --- |
| `alang` | `mpv.conf` | Lista de prioridade dos idiomas de áudio. |
| `slang` | `mpv.conf` | Lista de prioridade dos idiomas de legenda. |
| `aid` | `mpv.conf` ou execução | Seleciona manualmente uma faixa de áudio. |
| `sid` | `mpv.conf` ou execução | Seleciona manualmente uma legenda; `no` mantém as legendas desligadas. |
| `sub-auto` | `mpv.conf` | Controla o carregamento automático de legendas externas. |
| `track-auto-selection` | `mpv.conf` | Controla a seleção automática de faixas pelo mpv. |

O mpv.net normaliza e compara códigos de idioma, mas não reescreve o
`mpv.conf` nem substitui as configurações de áudio e legenda definidas pelo
usuário.

## `input.conf`

Responsável por atalhos, comandos e menu.

Arquivos envolvidos:

- `src/MpvNet/Configuration/InputConf.cs`;
- `src/MpvNet/Utilities/InputHelp.cs`;
- `src/MpvNet/Models/Binding.cs`;
- `src/MpvNet/Command.cs`;
- `src/MpvNet.Windows/Commands/GuiCommand.cs`.

Como o arquivo é processado:

- Se o arquivo usa a sintaxe de menu (`App.MenuSyntax`), seu conteúdo serve de base para o menu.
- Caso contrário, o mpv.net combina os atalhos padrão de `InputHelp.GetDefaults()` com os atalhos do usuário. Os atalhos do usuário podem substituir os padrões.
- O conteúdo final pode ser enviado ao mpv por `input-conf=memory://...`.
- Os rótulos padrão do menu usam o idioma ativo da interface. Rótulos definidos pelo usuário permanecem como estão no `input.conf`.

Migrações automáticas:

- `script-message mpv.net` é substituído por `script-message-to mpvnet`.
- `/docs/Manual.md` é substituído por `/docs/manual.md`.
- Links de `stax76/mpv.net` são atualizados para `WandersondeSouza/mpv.net`.
- Links do manual com `/blob/main/docs/` são atualizados para `/blob/master/docs/`, branch padrão do repositório.
- Quando uma migração altera o arquivo, o mpv.net cria o backup `input.conf.backup`.

## `settings.xml`

Arquivo persistido por `SettingsManager`.

Usado para preferências internas como:

- volume;
- mute;
- dispositivo de áudio;
- arquivos recentes;
- flags de migração já aplicadas.

Esse arquivo guarda o estado interno do frontend e não substitui `mpv.conf` nem
`mpvnet.conf`. Se ainda não existir, o volume inicial será `100`.

## Temas e atalhos globais

`Theme.Init()` lê `theme.conf` quando o arquivo existe na pasta ativa de
configuração.

`GlobalHotkey` lê `global-input.conf` para registrar atalhos globais no Windows.

Ao alterar esses recursos, valide os temas claro e escuro, o registro de atalhos
globais e possíveis conflitos com outros programas.

## Opções iniciais da linha de comando

`CommandLine` processa argumentos no formato `--nome=valor`.

Algumas opções são aplicadas antes de `mpv_initialize`, incluindo:

- `config-dir`;
- `demuxer-cache-dir`;
- `icc-cache-dir`;
- `gpu-shader-cache-dir`;
- `input-conf`;
- `scripts`;
- `script-opts`;
- `terminal`;
- `input-terminal`;
- `idle`;
- `log-file`.

Quando o usuário define `--config-dir`, o frontend inteiro e o mpv usam essa
pasta desde a inicialização. Um `--input-conf` explícito continua prevalecendo
na configuração nativa; o frontend não o substitui por uma nova leitura tardia.

## Fluxo de configuração

1. `Player.ConfigFolder` usa a seleção central de `AppPaths`: CLI explícita, `MPVNET_HOME`, `portable_config` sem MSIX e pasta local padrão.
2. O expurgo de temporários do frontend é agendado em segundo plano.
3. O cache do mpv é direcionado para `AppPaths.Cache`.
4. O aplicativo lê os arquivos de configuração. `mpv.conf`, `mpvnet.conf` e `input.conf` recebem tratamento específico.
5. `settings.xml`, `theme.conf` e `global-input.conf` completam as preferências do frontend.
6. A interface e o libmpv usam esse estado inicial. O aplicativo salva as alterações em `settings.xml` e, quando necessário, atualiza arquivos durante migrações.

## Áreas críticas

### Compatibilidade

Não altere nomes de arquivos, ordem de resolução ou sintaxe sem uma migração compatível.

### Modo portátil

Em execução sem identidade MSIX, o mpv.net usa `portable_config` ao lado
do executável quando nenhuma opção de maior precedência seleciona a pasta.
Os arquivos de configuração ficam nela; o cache temporário e os logs continuam
na raiz de dados local definida por `AppPaths`.

Registre a validação do ZIP portátil junto ao artefato e à versão testada. Veja
[Build e release](build-release.md).

### Limpeza de estado descartável

A primeira gravação temporária abre uma subpasta `Session-<GUID>` em
`AppPaths.Temp`. Um arquivo de controle aberto com acesso exclusivo identifica
a instância ativa. As playlists intermediárias são apagadas após o retorno de
`loadlist`. O fechamento tenta remover os relatórios e outros arquivos
restantes depois que o player libera a libmpv.

Ao iniciar, o frontend tenta recuperar sessões com mais de três dias quando
consegue abrir o controle com exclusividade. A migração remove playlists GUID
antigas e seus arquivos de escrita parcial reconhecidos na raiz de `Temp`.
Pastas antigas de capas sem controle de sessão só entram no expurgo quando
contêm exclusivamente arquivos reconhecidos e nenhuma outra instância está
em execução. A limpeza pula itens offline, pontos de redirecionamento e arquivos
bloqueados. O cache nativo, incluindo ICC, shaders e pastas explícitas do mpv,
segue a política da libmpv. O diagnóstico de manutenção registra contagens,
bytes e duração, com tipos de exceção para falhas de acesso.

### Migrações automáticas

`App.ApplyShowMenuFix`, `App.ApplyInputDefaultBindingsFix` e
`InputConf.UpdateContent` podem alterar arquivos do usuário. Preserve o conteúdo
existente e mantenha essas alterações restritas ao necessário.

### Desempenho

O aplicativo lê a configuração na inicialização. Evite leituras repetidas e
processamento pesado nesse fluxo.
