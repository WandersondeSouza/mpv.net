# MPV.NET Media Player | Revisão de recursos, desempenho e arquitetura

## Como executar

Trabalhe no repositório WandersondeSouza/mpv.net. A inspeção estática de 14/12/2026 usou master em 0635ce005347e889f13357ebe00d01edde1a66fa e examinou 31 arquivos C# selecionados, incluindo um de testes. Os números de linha abaixo pertencem a essa base. Revalide no HEAD atual. Não há medições de runtime ou execução de Sonar nesta referência.

Leia AGENTS.md, .agents/prompts/code-quality-master.md, .agents/skills/code-quality-auditor/SKILL.md, docs/quality/README.md, README.md, docs/manual.md, docs/guia-operacional.md e docs/developer/{architecture,mpv-integration,windows-ui}.md. Confira git status, branch, SHA, SDK e ferramentas. Preserve mudanças locais.

- Modo auditoria (padrão). Faça o diagnóstico completo e entregue relatório conforme docs/quality/README.md. Não altere produção, dependências, CI ou testes. Sem autofix.
- Modo implementação. Quando o pedido de execução autorizar explicitamente as correções, use uma branch de trabalho a partir da base indicada ou da atual, faça primeiro o diagnóstico, depois testes de regressão e correções pequenas por tema. Não remova APIs públicas, não mude o framework nem publique release. Não faça push sem pedido. Não reescreva o player.

## Achados a validar em ordem de prioridade

### P1 | Seleção de áudio e legenda

Em src/MpvNet/Command.cs:64-120, CycleAudio e CycleSubtitles tratam aid/sid como posição. Em src/MpvNet/Integration/Mpv/MpvClient.cs:486-504, GetPropertyInt pode retornar zero. Com uma faixa e aid=0, o acesso tracks[aid - 1] usa -1. Com IDs 2 e 5 o incremento pode selecionar um ID inexistente. Compare Player.cs:351-407 e src/MpvNet.Windows/WinForms/MainForm.ContextMenu.cs:55-56. Verifique também como MediaInfo gera IDs sequenciais.

Reproduza com nenhuma, uma e várias faixas, áudio desativado, ID ausente, IDs descontínuos, legenda externa removida e troca rápida de mídia. Se confirmado, derive a próxima faixa da ordem e do ID válido do mpv, separe posição de exibição e identificador, mantenha a opção sem legenda e proteja textos curtos no OSD. Teste os comandos cycle-audio e cycle-subtitles. Não altere atalhos nem traduções.

### P1 | Fechamento e tempo de resposta

Em src/MpvNet.Windows/WinForms/MainForm.cs:1271-1293, OnFormClosing espera até 10 s na UI e depois chama Destroy. Em src/MpvNet/Integration/Mpv/Player.Lifecycle.cs:11-115, Destroy aguarda tarefas sincronamente sem limite explícito. Os 10 s não limitam o fechamento inteiro. Inspecione também MainForm.cs:1175-1242, MainForm.PlayerEvents.cs:46-53, MainForm.AudioArtwork.cs:63-82 e src/MpvNet.Windows/Program.cs:202-227. Não há deadlock comprovado.

Meça separadamente quit, evento de shutdown, cancelamento, término dos loops, descarte nativo e saída. Teste Close do usuário, quit do mpv, fechamento repetido, inicialização parcial, tarefa atrasada, falha e cancelamento. Se houver bloqueio, coordene fechamento assíncrono único com proteção de reentrada, respeitando a afinidade de thread. Um timeout deve gerar diagnóstico e manter segurança dos handles. Nunca destrua libmpv enquanto houver operações em curso. Preserve a distinção entre handles próprios e emprestados e o uso de mpv_destroy ou mpv_terminate_destroy. Não troque o problema por Task.Run sem supervisão.

### P2 | Consistência das faixas e trabalho dentro do lock

Em Player.cs:170-181 e 297-317 a lista pode ser substituída sob MediaTracksLock, mas a contagem na linha 303 ocorre antes do lock. MainForm.cs:67-104 faz quatro filtragens com ToArray, consulta o player e monta controles dentro do lock. GuiCommand.cs:389-398 também acessa a coleção diretamente. Meça espera e duração do lock ao abrir menus durante atualização. Teste alteração de faixas com a mesma contagem e mudança de mídia durante leitura. Avalie produzir no núcleo uma cópia consistente e pequena dos dados necessários, sem expor a lista mutável. Construa controles fora da região crítica. Preserve ordem, edições, seleção e legendas externas. Não mantenha lock de UI durante I/O.

### P2 | Cobertura de arquitetura e contratos

src/MpvNet.Tests/ArchitectureTests.cs:10-34 carrega apenas o assembly do núcleo. A segunda regra procura MpvNet.Integration.Mpv, enquanto MainPlayer e MpvClient declaram namespace MpvNet. Confirme os tipos realmente selecionados e faça o teste falhar se os conjuntos esperados estiverem vazios ou omitirem tipos representativos. Use tipos e assemblies reais, não deduza namespace pelo diretório. Valide a regra com um caso negativo isolado.

Mapeie referências entre MpvNet.Windows, MpvNet, serviços, configuração, extensões e interop. Verifique dependências circulares, negócio em eventos de UI, dependência do núcleo em controles Windows, uso direto de P/Invoke fora da fronteira prevista e dados mutáveis cruzando threads. Examine DTOs, snapshots e modelos por responsabilidade e consumidor. Não introduza repositório, serviço ou DTO sem necessidade concreta. Respeite as dependências documentadas e compatibilidade de extensões.

### P2 | Recursos e tarefas de capas

Em MainForm.AudioArtwork.cs:28-34 e 177 há tarefas de exclusão sem acompanhamento explícito. Verifique falhas, ordem de conclusão de comandos, limpeza da pasta temporária da sessão e encerramento imediato. Diferencie risco de arquivo residual de vazamento comprovado. Ao rastrear tarefas, evite aguardar antes do ponto que completa os comandos em Player.Lifecycle.cs. Verifique se exceções em DisposeManagedResources impedem etapas posteriores, incluindo components e base.Dispose em MainForm.Designer.cs. Preserve o designer.

Para toda a solução, inventarie criador, dono, tempo de vida e liberação em sucesso, falha e cancelamento de IDisposable/IAsyncDisposable, eventos estáticos, timers, CTS, streams, objetos GDI/COM, SMTC, processos auxiliares, yt-dlp, callbacks, buffers e handles nativos. Identifique quais processos pertencem ao mpv. Não encerre processos alheios nem descarte objetos compartilhados por chamada. Não adicione Close seguido de Dispose indiscriminadamente.

### P3 | Duplicação e obsolescência

- Player.cs:415-432 e 661-678 repetem a montagem de edições. Extraia uma rotina comum se as pré-condições forem mantidas, inclusive a condição externa do primeiro bloco, IDs, ordem e título localizado.
- Player.MediaLoading.cs:197-217 repete o reset de geração e tentativas. Preserve ResetPreparedPlaylistState apenas no fluxo original e a atomicidade do lock.
- Program.cs:230-278 repete inicialização e destruição em cinco caminhos de ajuda. Verifique o finally externo, argumentos, saída e códigos de retorno antes de simplificar.
- src/MpvNet/Services/ExtensionLoader.cs:81-87 declara uma fachada pública Obsolete. Preserve-a por compatibilidade. Procure usos internos substituíveis por ExtensionService. Não classifique como morto por ausência de referências diretas. Confira XAML, reflection, bindings, comandos por nome, scripts, extensões, serialização, P/Invoke e MSIX antes de sugerir exclusões.

## Verificação e entrega

1. No Windows com SDK compatível, registre versões, comandos, saídas resumidas e códigos de retorno. Siga o guia operacional. Execute sequencialmente na raiz, antes e depois de eventuais correções.

~~~powershell
dotnet --info
dotnet restore ./src/MpvNet.sln
dotnet build ./src/MpvNet.Windows/MpvNet.Windows.csproj --no-restore
dotnet run --project ./src/MpvNet.Tests/MpvNet.Tests.csproj --no-restore
dotnet format whitespace ./src/MpvNet.sln --verify-no-changes
git diff --check
~~~

2. O workflow code-quality-audit.yml desta base verifica espaços em branco. Inspecione analisadores Roslyn efetivamente habilitados, inclusive CA2000, CA2213, CA1063, CA1816, CS0618, IDE0051 e IDE0052. Use Sonar ou detector de clones versionado se disponível e autorizado. Não envie fontes para serviços externos. Separe gerados, terceiros e testes. Informe duplicação, complexidade, cobertura, avisos e dependências conforme evidência disponível. Marque métricas ausentes como não medidas.
3. Após aquecimento, repita pelo menos 30 ciclos comparáveis de abrir, trocar e parar mídias e faça ensaios separados de saída do processo. Registre handles, GDI/USER, memória privada, alocações, tarefas e processos remanescentes, mediana e p95 de abertura do menu e encerramento. Compare mesma máquina, build, mídia e configuração. Diferencie cache estabilizado de crescimento contínuo. Não conclua vazamento por uma amostra.
4. Valide arquivo local, pasta, URL controlada, live, playlist, drag/drop, capas, SMTC, áudio, legendas, menu, atalhos, fullscreen, DPI, temas, cursor/OSC e fechamento. Separe teste determinístico de reprodução externa. Não exponha URLs privadas ou credenciais.
5. Entregue relatório datado novo em docs/quality/reports, com escopo e exclusões, P0–P3, confiança, evidência arquivo/linha, reprodução, impacto, ação, testes, limites e resultados antes/depois. Diferencie legado, regressão, falso positivo e hipótese. Em implementação, exija testes verdes nas áreas modificadas, nenhuma nova falha de análise, nenhum acesso nativo após destruição, nenhuma seleção inválida e preservação das configurações, scripts e extensões. Registre validações impossíveis como pendentes e não declare ganhos sem medição.
