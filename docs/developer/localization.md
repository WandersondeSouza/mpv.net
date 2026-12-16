# Localização do MPV.NET Media Player

<a name="objetivo"></a>

O player carrega as traduções gettext da pasta `Locale` durante a execução.

## Tópicos

- [Idiomas disponíveis](#idiomas-disponíveis)
- [Variantes regionais e fallback](#normalização-e-fallback)
- [Interface, áudio e legenda](#interface-áudio-e-legenda)
- [Adicionar ou revisar um idioma](#como-adicionar-ou-revisar-um-idioma)
- [Extrair o catálogo-fonte](#extração-do-catálogo-fonte)
- [Validar traduções e pacotes](#validação-recomendada)

## Fluxo atual confirmado

Arquivos e responsabilidades:

- `lang/source.pot`: template gettext gerado a partir dos textos-fonte e base inglesa oficial.
- `lang/po/*.po`: catálogos dos 19 idiomas traduzidos.
- `lang/compile-mo-files.ps1`: compila arquivos `.po` para `.mo`.
- [Ferramentas auxiliares](../../tools/localization/README.md) para verificar duplicatas e revisar catálogos específicos.
- `src/MpvNet/Services/LanguageCatalog.cs`: centraliza catálogo de idiomas, normalização, fallback e seleção auxiliar de idiomas de mídia.
- `src/MpvNet.Windows/WPF/WpfTranslator.cs`: aplica o idioma de interface resolvido pelo serviço central em uma `CultureInfo`.
- `src/MpvNet.Windows/Resources/editor_conf.txt`: lista os valores aceitos pelo editor de configuração para a opção `language`.
- `src/Tools/build-release-package.ps1`: recompila os catálogos da pasta `Locale` para o pacote.

O inglês é o idioma-fonte do mpv.net. Por isso, não existe `lang/po/en.po` nem `Locale/en/LC_MESSAGES/mpvnet.mo` gerado pelo fluxo normal. Quando a interface está em inglês, o gettext usa os próprios `msgid` em inglês como texto final.

Use `lang/source.pot` como base. Mantenha as mesmas entradas ativas em cada `.po`, com uma tradução para cada chave.

Na inicialização, `App.Init` lê `mpvnet.conf` e aplica os argumentos `--language`
antes de gerar menus e a mensagem inicial do mpv. O último argumento prevalece
sobre o arquivo de configuração; aliases e fallback usam o resolvedor existente.
Assim, a mensagem para soltar arquivos acompanha o idioma solicitado desde a
abertura. As opções explícitas `osd-msg1` em `mpv.conf` ou na linha de comando
continuam prevalecendo sobre a mensagem padrão traduzida.

O player procura os catálogos compilados no caminho abaixo.

```text
Locale/<cultura>/LC_MESSAGES/mpvnet.mo
```

Exemplo para português brasileiro:

```text
Locale/pt_BR/LC_MESSAGES/mpvnet.mo
```

<a name="implementacao-atual"></a>
<a name="idiomas-disponiveis"></a>

## Idiomas disponíveis

Os 20 idiomas abaixo possuem mapeamento em `LanguageCatalog.cs` e valor público aceito por `language`. Os 19 idiomas traduzidos possuem arquivo `.po` e pasta `Locale`; o inglês usa a base nativa em `source.pot`.

| Idioma | Valor de `language` | Arquivo PO | Pasta Locale | CultureInfo |
| --- | --- | --- | --- | --- |
| Búlgaro | `bulgarian` | `lang/po/bg.po` | `Locale/bg/LC_MESSAGES/` | `bg` |
| Chinês simplificado | `chinese-china` | `lang/po/zh_CN.po` | `Locale/zh_CN/LC_MESSAGES/` | `zh-CN` |
| 繁體中文（台灣） | `chinese-taiwan` | `lang/po/zh_TW.po` | `Locale/zh_TW/LC_MESSAGES/` | `zh-TW` |
| 繁體中文（香港） | `chinese-hongkong` | `lang/po/zh_HK.po` | `Locale/zh_HK/LC_MESSAGES/` | `zh-HK` |
| हिन्दी | `hindi` | `lang/po/hi_IN.po` | `Locale/hi_IN/LC_MESSAGES/` | `hi-IN` |
| العربية | `arabic` | `lang/po/ar_SA.po` | `Locale/ar_SA/LC_MESSAGES/` | `ar-SA` |
| Українська | `ukrainian` | `lang/po/uk_UA.po` | `Locale/uk_UA/LC_MESSAGES/` | `uk-UA` |
| Bahasa Indonesia | `indonesian` | `lang/po/id_ID.po` | `Locale/id_ID/LC_MESSAGES/` | `id-ID` |
| Inglês | `english` | nativo | nativo | `en` |
| Espanhol | `spanish` | `lang/po/es.po` | `Locale/es/LC_MESSAGES/` | `es` |
| Francês | `french` | `lang/po/fr.po` | `Locale/fr/LC_MESSAGES/` | `fr` |
| Alemão | `german` | `lang/po/de.po` | `Locale/de/LC_MESSAGES/` | `de` |
| Italiano | `italian` | `lang/po/it.po` | `Locale/it/LC_MESSAGES/` | `it` |
| Japonês | `japanese` | `lang/po/ja.po` | `Locale/ja/LC_MESSAGES/` | `ja` |
| Coreano | `korean` | `lang/po/ko.po` | `Locale/ko/LC_MESSAGES/` | `ko` |
| Polonês | `polish` | `lang/po/pl.po` | `Locale/pl/LC_MESSAGES/` | `pl` |
| Português do Brasil | `portuguese-brazil` | `lang/po/pt_BR.po` | `Locale/pt_BR/LC_MESSAGES/` | `pt-BR` |
| Português de Portugal | `portuguese-portugal` | `lang/po/pt_PT.po` | `Locale/pt_PT/LC_MESSAGES/` | `pt-PT` |
| Russo | `russian` | `lang/po/ru.po` | `Locale/ru/LC_MESSAGES/` | `ru` |
| Turco | `turkish` | `lang/po/tr.po` | `Locale/tr/LC_MESSAGES/` | `tr` |

Em configurações antigas, `system` é tratado como seleção pelo idioma do Windows. Na inicialização, uma opção explícita tem prioridade. Sem ela, o player resolve o idioma a partir da cultura de interface do Windows. A falta de correspondência leva ao inglês. O editor mostra os valores públicos suportados e apresenta a opção efetiva ao abrir uma configuração antiga com `system`.

Quando `alang` está definido, a interface usa o primeiro idioma suportado dessa lista de prioridade como preferência de idioma. Essa escolha vem do valor declarado em `alang`, não do idioma real da faixa de áudio ou legenda selecionada pelo arquivo em reprodução. Se nenhum item de `alang` for suportado, o resolvedor usa a cultura de interface da thread naquele momento, com fallback para inglês. A legenda (`slang`/`sid`) não participa dessa escolha.

## Arquitetura central de idiomas

O código de idioma fica centralizado em `src/MpvNet/Services/LanguageCatalog.cs`:

- `LanguageNormalizer`: normaliza códigos ISO 639-1, ISO 639-2, nomes comuns e valores BCP 47 para um formato interno consistente, como `pt-BR`, `es-MX`, `zh-CN` e `sr-Cyrl`.
- `LanguageFallbackResolver`: gera a ordem de fallback reutilizável para interface, áudio e legenda.
- `LocalizationService`: resolve o idioma de inicialização, escolhas manuais e listas vindas de `alang` para o nome público aceito pelo mpv.net.
- `MediaLanguageService`: monta prioridades e compara faixas de audio/legenda com as mesmas regras de normalização e fallback.

Não criar normalizadores ou fallbacks paralelos em `WpfTranslator`, `Player.cs` ou controles de configuração. Novos idiomas devem entrar pelo catálogo central e, quando forem idiomas de interface traduzidos, também pelo bloco `language` em `editor_conf.txt` e pelos catálogos gettext.

<a name="normalizacao-e-fallback"></a>

## Normalização e fallback

A normalização aceita códigos e nomes como `eng`, `en_US`, `Portuguese`, `Português do Brasil`, `spa`, `fr_CA`, `zho`, `Simplified Chinese`, `jpn`, `ger` e `Italian`, retornando valores BCP 47 quando possível.

Para a interface, `LocalizationCultureResolver` aplica primeiro o mapa oficial
de culturas suportadas pelo projeto. Variantes regionais não ganham arquivos
gettext próprios; elas apontam para o idioma base já traduzido.

A [lista de idiomas](#idiomas-disponíveis) identifica as culturas-base e os
catálogos. As variantes abaixo usam essa mesma lista.

Mapeamento de variantes:

| Cultura recebida | Cultura usada |
| --- | --- |
| `bg-BG` | `bg` |
| `de-DE`, `de-AT`, `de-CH`, `de-LI`, `de-LU` | `de` |
| `en-US`, `en-GB`, `en-AU`, `en-CA`, `en-NZ`, `en-IE`, `en-IN`, `en-ZA`, `en-SG`, `en-HK` | `en` |
| `es-ES`, `es-MX`, `es-AR`, `es-CL`, `es-CO`, `es-PE`, `es-UY`, `es-VE`, `es-EC`, `es-BO`, `es-PY`, `es-CR`, `es-DO`, `es-GT`, `es-HN`, `es-NI`, `es-PA`, `es-PR`, `es-SV`, `es-US` | `es` |
| `fr-FR`, `fr-CA`, `fr-BE`, `fr-CH`, `fr-LU`, `fr-MC` | `fr` |
| `it-IT`, `it-CH` | `it` |
| `ja-JP` | `ja` |
| `ko-KR` | `ko` |
| `pl-PL` | `pl` |
| `pt-BR` | `pt-BR` |
| `pt-PT`, `pt-AO`, `pt-MZ`, `pt-CV`, `pt-GW`, `pt-ST`, `pt-TL`, `pt-MO` | `pt-PT` |
| `ru-RU`, `ru-BY`, `ru-KZ`, `ru-KG`, `ru-MD` | `ru` |
| `tr-TR`, `tr-CY` | `tr` |
| `zh`, `zh-CN`, `zh-SG`, `zh-Hans`, `zh-Hans-TW` | `zh-CN` |
| `zh-TW`, `zh-Hant`, `zh-Hant-CN` | `zh-TW` |
| `zh-HK`, `zh-MO`, `zh-Hant-HK`, `zh-Hant-MO` | `zh-HK` |
| `hi`, `hi-IN`, `hin` | `hi-IN` |
| `ar`, `ar-SA`, `ar-EG`, `ar-AE`, `ara` | `ar-SA` (somente texto) |
| `uk`, `uk-UA`, `ukr` | `uk-UA` |
| `id`, `id-ID`, `ind` | `id-ID` |

A escrita chinesa explícita tem precedência sobre a região. Não inferir chinês
simplificado de uma variante tradicional quando o catálogo solicitado estiver
ausente. Outros idiomas/variantes sem suporte usam o inglês nativo. Nomes
nativos dos seis novos idiomas também são aceitos pelo resolvedor como aliases.
No seletor, os nomes dos 20 idiomas seguem o idioma ativo da interface, usando
os catálogos gettext; inglês usa nomes legíveis do texto-fonte. Ao trocar o
idioma, a lista e o texto selecionado são atualizados junto com o editor aberto.
Os valores gravados, como `portuguese-brazil`, continuam literais.

A resolução segue esta ordem.

1. cultura base oficial resolvida pelo mapa acima;
2. idioma base genérico quando a família tem apenas um idioma oficial no projeto, como `de`, `en`, `es`, `fr`, `it`, `ja`, `ko`, `pl`, `ru` e `tr`;
3. idioma padrão, hoje inglês, quando o chamador permitir fallback padrão;
4. texto nativo/fonte caso o gettext não encontre catálogo.

Variantes com escrita diferente exigem cuidado. O fallback central não cruza
automaticamente `zh-CN` com `zh-TW` nem `sr-Cyrl` com `sr-Latn`. Português
brasileiro e português de Portugal também permanecem separados: `pt-BR` não
cai para `pt-PT`, e `pt-PT` não cai para `pt-BR`.

<a name="interface-audio-e-legenda"></a>

## Interface, áudio e legenda

Em `mpvnet.conf`, use `language` para definir a interface. O
`mpv.conf` usa `alang` para ordenar as preferências de áudio e
`slang` para as de legenda. Depois da inicialização, um `alang`
não vazio também pode selecionar a interface, conforme o
[catálogo de idiomas](#idiomas-disponíveis).

### Escrita, direção e região

Os seis catálogos adicionais usam o inglês como referência, com revisão de
termos técnicos e variantes: por exemplo, `播放清單`/`播放列表`,
`軟體`/`軟件` e `義大利語`/`意大利語`. Os parâmetros e nomes de filtros do
mpv permanecem literais; não se traduzem valores gravados no arquivo de
configuração nem títulos fornecidos pelo usuário.

`CurrentUICulture` seleciona o texto e os plurais. `CurrentCulture`, o
`FormatProvider` do NGettext e o `Language` de formatação do WPF preservam a
região do usuário: texto árabe `ar-SA` não transforma números/calendário de
`ar-EG` ou `ar-AE` em formatação saudita.

O `WpfTranslator` guarda apenas o último par de idioma configurado e cultura
resolvida pelo `LocalizationService`. A mudança de idioma refaz a resolução.
Cada tradução reaplica a cultura de interface na thread que a pediu e mantém
a formatação regional atual. Os textos continuam vindo do catálogo ativo.

`InterfaceLayout` aplica recursos dinâmicos RTL/LTR a janelas, menus e diálogos.
Campos de caminhos, comandos, URLs e atalhos continuam LTR; isoladores bidi são
usados somente em cópias de exibição. A família composta `Global User Interface`
usa o fallback tipográfico do Windows para CJK, devanágari, árabe e cirílico.
O frontend não espelha vídeo nem muda o renderizador de legendas do mpv.

O seletor atualiza os textos do editor aberto, a árvore, menus, título acessível
e taskbar, sem substituir os valores editados. A gravação conserva um alias
preexistente, como `language=zh-Hant`, quando a seleção não mudou. Ao reabrir,
uma categoria salva no idioma anterior volta à categoria geral traduzida se
não existir no idioma atual. Reiniciar continua sendo recomendado para aplicar
todas as opções; a seleção de áudio/legenda permanece a cargo do mpv.

Os testes com catálogos de exemplo cobrem contextos e todas as formas plurais
dos idiomas adicionais. O OSD inicial, os erros, os atalhos e os comandos
compartilham o catálogo de interface.

Configure a interface, o áudio e as legendas separadamente.

- Interface: `mpvnet.conf`, opção `language`, com valores como `english`, `portuguese-brazil` e `portuguese-portugal`.
- Áudio preferido: `mpv.conf`, opção nativa do mpv `alang`.
- Legenda preferida: `mpv.conf`, opção nativa do mpv `slang`.
- Seleção manual em runtime: propriedades nativas `aid` e `sid`.
- Carregamento automático de legendas externas: opção nativa `sub-auto`.

O mpv seleciona as faixas com `alang`, `slang`, `aid`, `sid`,
`sub-auto` e `track-auto-selection`, e publica as faixas em `track-list`.
O frontend normaliza códigos, resolve aliases e exibe os metadados.

Exemplo de preferências de faixa em `mpv.conf`.

```ini
alang=por,pt-BR,eng
slang=pt-BR,por,eng
sub-auto=exact
```

## Como adicionar ou revisar um idioma

1. Crie o arquivo `lang/po/<cultura>.po` a partir de `lang/source.pot`.

   Mantenha o inglês no `lang/source.pot`. O fluxo normal usa os `msgid` diretamente.

2. Preencha os metadados. O exemplo usa português brasileiro. Ajuste
   `Language`, `Language-Team` e `Plural-Forms` para o idioma escolhido.

   ```po
   msgid ""
   msgstr ""
   "Project-Id-Version: mpv.net\n"
   "Report-Msgid-Bugs-To: \n"
   "POT-Creation-Date: 2025-10-06 00:24+0200\n"
   "PO-Revision-Date: YEAR-MO-DA HO:MI+ZONE\n"
   "Last-Translator: FULL NAME <EMAIL@ADDRESS>\n"
   "Language-Team: Portuguese (Brazil)\n"
   "Language: pt_BR\n"
   "MIME-Version: 1.0\n"
   "Content-Type: text/plain; charset=UTF-8\n"
   "Content-Transfer-Encoding: 8bit\n"
   "Plural-Forms: nplurals=2; plural=(n > 1);\n"
   ```

3. Traduza os `msgstr` e preserve os `msgid`.

4. Adicione o valor público ao bloco `language` em `src/MpvNet.Windows/Resources/editor_conf.txt`.

   ```text
   option = portuguese-brazil
   ```

   O nome deve seguir o estilo dos valores existentes, como `chinese-china`, `portuguese-brazil` e `portuguese-portugal`.

5. Registre o idioma na tabela do [catálogo central](../../src/MpvNet/Services/LanguageCatalog.cs).
   Informe o valor público de `language`, a cultura BCP 47, a pasta do
   catálogo gettext e os aliases de entrada. Para um idioma traduzido,
   indique a presença do catálogo no campo `HasGettextCatalog`.

6. Ajuste o fallback central para as regiões específicas quando necessário.
   Preserve o comportamento dos demais idiomas.

   Atualize também `Package.appxmanifest` (culturas declaradas) e o payload
   explícito de `MpvNet.Pacote.wapproj`. `validate-package-contents.ps1` exige um
   `.mo` não vazio para cada `.po`, inclusive em ZIP/MSIX aninhados.

7. Execute a [validação dos catálogos e pacotes](#validação-recomendada).
   Confira a saída em `Locale/<cultura>/LC_MESSAGES/mpvnet.mo`.

## Como adicionar uma nova variante regional

1. Não criar novo arquivo `.po` nem pasta `Locale` se a variante usa texto igual
   ao idioma base já existente.
2. Adicionar a variante em `LocalizationCultureResolver` apontando para a
   cultura base oficial.
3. Ampliar os testes de idioma em `src/MpvNet.Tests/LocalizationExpansionTests.cs`
   e os casos existentes em `Program.cs` quando aplicável, cobrindo a resolução
   da variante e o fallback final.
4. Atualize a tabela de variantes.

Exemplo: para mapear uma nova variante de espanhol, adicionar a cultura ao mapa
central apontando para `es`; não criar `lang/po/es_MX.po`.

## O que preservar

- Não renomear idiomas existentes.
- Não reintroduzir `language=system`.
- Não criar `lang/po/en.po` sem uma decisão explícita de mudar o contrato de localização.
- Manter `lang/source.pot` como base inglesa oficial para paridade dos `.po`.
- Não remover nem substituir a referência histórica a Transifex/upstream.
- Não tratar `.resx` como fonte principal da tradução gettext da interface.
- Não alterar o formato de `mpvnet.conf`; o usuário deve continuar podendo definir `language=<valor>`.
- Não misturar `language` com preferência de áudio ou legenda; para mídia, preservar `alang` e `slang` do mpv.

<a name="extracao-do-catalogo-fonte"></a>

## Extração do catálogo-fonte

O script `lang/update-gettext-catalogs.ps1` gera a lista de fontes em um arquivo
temporário, sempre com caminhos relativos ao repositório. Não versionar novamente
`lang/cs-files.txt`: listas persistidas acumulam caminhos absolutos da máquina e
fontes geradas. A extração ignora `bin`, `obj`, `artifacts`, `AppPackages`,
`.venv`, o projeto de testes e `Resources.Designer.cs`, mas inclui os textos
declarados por `AddMenuItem(...)`, XAML e `editor_conf.txt`.

<a name="validacao-recomendada"></a>

## Validação recomendada

Os scripts de atualização, validação e compilação usam
`lang/resolve-python.ps1`. O script testa os
executáveis `python` na ordem do PATH, depois o launcher `py -3` e, por fim,
`python3`. Um atalho da Microsoft Store que retorna 9009 é ignorado. O build
precisa de uma instalação funcional do Python 3 mesmo com o Gettext disponível.
Se a seleção falhar, instale o Python 3 ou disponibilize um desses comandos
ao processo do Visual Studio e reabra a IDE após alterar o ambiente.

A verificação de disponibilidade ocorre antes do processamento. Um erro real
de tradução interrompe o build sem repetir a validação em outro interpretador.
Execute os comandos abaixo na raiz do repositório.

```powershell
$python = & .\lang\resolve-python.ps1
.\lang\validate-po-files.ps1 -ValidateOnly
& $python .\lang\test-language-expansion.py
.\lang\compile-mo-files.ps1 .\src\MpvNet.Windows\bin\Debug\win-x64
& $python .\lang\verify-language-expansion.py --mo-directory .\src\MpvNet.Windows\bin\Debug\win-x64
& .\src\Tools\test-localization-package.ps1
dotnet run --project .\src\MpvNet.Tests\MpvNet.Tests.csproj --no-restore
dotnet build .\src\MpvNet.Windows\MpvNet.Windows.csproj --no-restore
```

O comando `.\lang\validate-po-files.ps1 -ValidateOnly` verifica a paridade. Ele confirma que `lang/source.pot` não tem duplicatas, que cada `.po` traduzido corresponde ao `source.pot` e que `lang/po/en.po` não foi criado indevidamente.

Os testes cobrem os 20 idiomas base, aliases, culturas do Windows, `alang`,
persistência, fallback, separação das variantes chinesas/portuguesas, carregamento
real no NGettext, erro/OSD, contextos e placeholders. A expansão também possui
testes STA de editor aberto, retorno de idioma, RTL/LTR, valores não salvos,
formatação `ar-EG` e glifos CJK/devanágari/árabes/cirílicos.

`verify-language-expansion.py` verifica todas as chaves dos seis novos catálogos,
flags fuzzy, codificação, tokens, números, escapes, cabeçalhos e consultas reais
nos binários GNU MO. Também testa a compilação Python offline; os comprimentos
das strings MO excluem o terminador NUL. `compile-mo-files.ps1` usa `msgfmt
--check` quando disponível e aborta em erros, sem ignorar catálogos inválidos.
O fluxo de release recompila as fontes atuais em vez de reutilizar um `Locale`
incompleto. `update-source-pot-fallback.py` mantém a distinção de maiúsculas e
minúsculas exigida pelo gettext, por exemplo `Cache` e `cache`.

### Verificação manual

- iniciar com `mpvnet.exe --language=portuguese-brazil`;
- iniciar com `mpvnet.exe --language=portuguese-portugal`;
- iniciar com `mpvnet.exe --language=spanish`;
- iniciar com `mpvnet.exe --language=italian`;
- iniciar com `mpvnet.conf` contendo `language=portuguese-brazil`;
- confirmar que um idioma inválido continua caindo para inglês;
- confirmar que idiomas existentes, como `german` e `chinese-china`, continuam funcionando;
- em release, confirmar que o ZIP contém os arquivos `.mo` esperados em `Locale/<cultura>/LC_MESSAGES/mpvnet.mo`.

## Riscos

Um valor divergente entre o catálogo, a pasta de saída e o WPF pode fazer a interface voltar ao texto-fonte. Confira os campos de `pt-BR`.

| Item | Valor |
| --- | --- |
| Opção em `mpvnet.conf` | `language=portuguese-brazil` |
| Arquivo PO | `lang/po/pt_BR.po` |
| Pasta Locale | `Locale/pt_BR/LC_MESSAGES/` |
| CultureInfo | `pt-BR` |

<a name="auditoria-de-traducao"></a>

## Auditoria de tradução

Execute as verificações de paridade e idioma.

```powershell
.\lang\validate-po-files.ps1 -ValidateOnly
$python = & .\lang\resolve-python.ps1
& $python .\lang\audit-catalog-languages.py --fail-on-candidates
```

O primeiro comando verifica a [paridade](#validação-recomendada). Preserve os placeholders dos `msgid` e encaminhe termos ambíguos para revisão humana.

`audit-catalog-languages.py` complementa a paridade com heurísticas para prosa
inglesa idêntica, rótulos comuns sem tradução e fragmentos ingleses repetidos.
Um resultado sem candidatos reduz omissões óbvias, mas não certifica a qualidade
estilística nem substitui revisão por falantes do idioma.

<a name="inventário-da-expansão"></a>

<a name="registro-inicial-da-expansão-de-seis-idiomas--2026-10-27"></a>
<a name="revisão-final-dos-catálogos-e-das-imagens-da-store--2026-10-27"></a>
<a name="cache-automático-de-streaming--08112026"></a>

## Escopo da validação

O player oferece [20 idiomas](#idiomas-disponíveis). O inglês usa os textos
originais e os outros 19 idiomas usam catálogos gettext. Para verificar a
cobertura atual, compare os arquivos `.po` com `lang/source.pot` seguindo a
[validação recomendada](#validação-recomendada).

O teste de pacote verifica pastas, ZIPs e pacotes da Store aninhados.
Ele rejeita catálogos ausentes ou vazios. Instalação, atualização e
certificação da Store exigem validação separada.

Ao revisar o editor, alterne o idioma com uma opção em edição. Confira se
o rótulo e a ajuda mudam sem alterar o valor escolhido. Por exemplo, a chave
`automatic-network-cache` permanece literal em qualquer idioma.
