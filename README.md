# MPV.NET Media Player

Player para Windows x64 baseado no mpv.net e no mpv/libmpv. Reproduz arquivos,
playlists e streams com os comandos e arquivos de configuração do mpv.

## Download

Escolha o [instalador ou ZIP portátil](https://github.com/WandersondeSouza/mpv.net/releases)
ou instale pela [Microsoft Store](https://apps.microsoft.com/detail/9N441SP6XHLD).
Requer Windows 10 versão 2004 (build 19041) ou posterior.

## Uso rápido

Arraste arquivos para a janela ou use `Ctrl+v` para abrir um caminho ou uma URL
da área de transferência. Abra as configurações com `Ctrl+,`.

Com `mpvnet.exe` no `PATH`, você também pode abrir mídia pelo PowerShell.

```powershell
mpvnet.exe "C:\Videos\filme.mp4"
mpvnet.exe "C:\Listas\iptv.m3u"
mpvnet.exe "https://example.com/live/index.m3u8"
```

## Documentação principal

| Quero | Onde consultar |
| --- | --- |
| Instalar e usar o player | [Manual](docs/manual.md) e [atalhos](docs/ATALHOS.md) |
| Configurar o player ou usar o ZIP portátil | [Arquivos e ordem de busca](docs/CONFIGURACAO.md) |
| Iniciar o player a partir de outro aplicativo | [Parâmetros de vídeo, título e idioma](docs/manual.md#integração-por-parâmetros-vídeo-título-e-idioma) |
| Investigar uma falha | [Diagnóstico e logs](docs/logging.md) |
| Comunicar uma vulnerabilidade | [Política de segurança](SECURITY.md) |

### Desenvolvimento

- [Compilar, testar e publicar](docs/guia-operacional.md) · [Build, MSIX e release](docs/developer/build-release.md)
- [Arquitetura](docs/developer/architecture.md) · [Configuração](docs/developer/configuration.md) · [Integração com mpv/libmpv](docs/developer/mpv-integration.md)
- [Interface Windows](docs/developer/windows-ui.md) · [Localização](docs/developer/localization.md)
- [Auditorias de qualidade](docs/quality/README.md) · [Orientações para agentes](.ai/README.md)

## Compatibilidade de CPU do libmpv

O player tenta a variante `x86_64-v3` em CPUs compatíveis e usa a normal como
alternativa. Veja [como identificar a variante carregada](docs/developer/mpv-integration.md#carregamento-dual-de-libmpv).

## Apresentação do player

![MPV.NET Media Player em Português do Brasil](docs/img/player/Player00.png)

![Menu de contexto do MPV.NET Media Player em Português do Brasil](docs/img/player/Player01.png)

![Reprodução de vídeo no MPV.NET Media Player](docs/img/player/Player02.png)

## Apoie o MPV.NET Media Player

Sua contribuição voluntária ajuda a manter e melhorar o MPV.NET. A contribuição
é opcional e única, não libera funcionalidades nem cria licença ou assinatura.
O MPV.NET continua gratuito.

Acesse a [página oficial de apoio](https://www.gestaodesistemas.com.br/mpvnet).
