# Otimizar os controles de mídia do Windows e disponibilizar diagnóstico de reprodução na versão da Store

Trabalhe no repositório `WandersondeSouza/mpv.net`. Implemente, teste e documente duas melhorias no MPV.NET Media Player.

1. Reduzir as consultas ao libmpv feitas pela interface durante a reprodução.
2. Adicionar a ação “Copiar diagnóstico da reprodução” à versão distribuída do player, inclusive ao pacote da Microsoft Store.

O objetivo é manter a interface responsiva e permitir que um usuário forneça informações úteis quando um vídeo local ou online travar. O congelamento observado em vídeos longos do YouTube é um cenário de investigação. Só atribua uma causa se conseguir demonstrá-la.

## Antes de alterar o código

- Leia o `AGENTS.md` aplicável e as orientações do repositório para integração com libmpv, interface Windows, localização e testes.
- Confirme o fluxo atual na branch de trabalho. Comece por `src/MpvNet.Windows/WinForms/MainForm.MediaTransport.cs`, `UpdateMediaTransport()` e `BuildMediaTransportSnapshot()` e pelos eventos que os acionam. Identifique também como o resultado chega aos controles de mídia do Windows (SMTC) e à miniatura da barra de tarefas.
- Consulte `docs/logging.md`, `docs/developer/windows-ui.md` e `docs/developer/mpv-integration.md`. Localize o código que classifica falhas de streaming, trata buffering e protege informações privadas. Verifique quais dados estão disponíveis no build distribuído e quais dependem de compilação de diagnóstico.
- Verifique se alterações recentes já atendem a parte do pedido. Aproveite a implementação existente e concentre o trabalho nas lacunas confirmadas.

## Item 1 — Reduzir consultas ao libmpv na thread da interface

Hoje, o fluxo identificado pode reconstruir o estado completo dos controles a cada disparo do temporizador. Investigue quais propriedades realmente precisam ser lidas periodicamente, quais já estão disponíveis no estado observado do player e quais podem ser atualizadas por evento.

### Implementação esperada

- Durante reprodução estável, atualize pelo temporizador apenas o necessário para manter a linha do tempo correta. Evite reler título, artista, álbum, capa e lista de faixas a cada avanço da posição.
- Reaproveite os eventos e mecanismos de observação existentes. Atualize metadados, disponibilidade dos botões, duração e capacidade de busca quando os respectivos dados mudarem. Considere que uma rádio pode mudar de música e título sem trocar de URL e que a duração ou a janela de busca pode mudar durante um stream.
- Na troca rápida de mídia, descarte atualizações atrasadas do item anterior. Ao parar ou fechar o player, limpe o estado publicado e respeite o ciclo de vida do cliente nativo. Preserve as proteções existentes contra acesso ao libmpv durante o encerramento.
- Mantenha corretos play/pause, anterior/próximo, busca, capa, título e controles da barra de tarefas. Preserve a diferença entre vídeo sob demanda, transmissão ao vivo e mídia com busca parcial. Para comandos que dependem da posição exata, confirme se é necessário consultar a posição no momento do comando.
- Evite criar outro temporizador ou transferir indiscriminadamente chamadas nativas para `Task.Run`. Use o modelo de concorrência já adotado no projeto.

### Evidência exigida

Compare antes e depois usando a mesma mídia, a mesma janela de observação e a mesma configuração. Registre o número de leituras nativas por atualização periódica e, quando houver ambiente Windows adequado, o tempo gasto na thread da interface. A instrumentação de medição pode ser temporária.

O aceite principal é verificável: durante reprodução estável, o avanço da posição não deve provocar nova varredura das faixas nem releitura dos metadados estáveis. Quando um desses dados realmente mudar, os controles devem refletir a mudança.

## Item 3 — Copiar diagnóstico da reprodução

Adicione uma ação de menu chamada **Copiar diagnóstico da reprodução**, preferencialmente em **Ajuda**, seguindo a organização real do menu. A ação deve funcionar no build normal, inclusive na distribuição pela Microsoft Store, sem exigir modo debug, instalação adicional ou reinicialização.

### Conteúdo do resumo

Gere texto curto, legível e adequado para colar em uma issue ou mensagem de suporte. Inclua, quando disponível:

- Versão do MPV.NET Media Player e versão ou variante do libmpv carregada.
- Tipo de origem, como arquivo local, stream HTTP, transmissão ao vivo ou página processada pelo yt-dlp. Use somente a categoria.
- Estado da reprodução, posição, duração e codecs de áudio e vídeo, quando conhecidos.
- Estado de buffering, quantidade de mídia em buffer ou taxa de entrada, se essas informações estiverem disponíveis e forem pertinentes. Identifique claramente unidades e valores indisponíveis. Taxa desconhecida não equivale a zero.
- Última categoria de erro conhecida para o item, como rede, resolução da URL ou decodificação. Diferencie um erro efetivamente reportado de uma observação de espera ou buffering. Quando a causa for desconhecida, informe isso.

### Comportamento e privacidade

- Monte o resumo a partir de uma lista explícita de campos permitidos. Reaproveite as classificações e proteções já existentes. Não copie linhas brutas de log, argumentos, cabeçalhos, cookies, credenciais, tokens, URLs, títulos de mídia ou caminhos locais para a área de transferência.
- Garanta que a informação continue acessível logo após uma falha que descarregue a mídia. Nesse caso, identifique o registro como a **última reprodução**. Ao iniciar outro item, não associe a ele o erro anterior. Mantenha apenas o estado mínimo necessário em memória.
- Gere o texto sob demanda. Não habilite logging detalhado permanente no build da Store nem introduza consultas nativas periódicas para alimentar esse recurso. A ação também deve funcionar quando o libmpv já tiver descarregado o item.
- Siga os padrões de menu, área de transferência, acessibilidade e localização do projeto. Atualize os idiomas suportados para os textos novos e apresente confirmação curta somente após a cópia ter sucesso. Se a área de transferência estiver indisponível, trate a falha sem interromper a reprodução.

## Testes e critérios de aceite

Use os testes existentes como base. Acrescente cobertura direcionada para os comportamentos que hoje não estão protegidos.

| Cenário | Resultado esperado |
|---|---|
| Vídeo local com várias faixas | A posição avança sem reler metadados nem percorrer as faixas a cada ciclo. Alterar a faixa atualiza o estado correspondente. |
| Rádio que muda o título na mesma URL | O título nos controles do Windows acompanha a mudança. |
| Pausa, retomada, busca e troca rápida de item | A linha do tempo e os botões permanecem corretos. Nenhum evento atrasado restaura a capa, o título ou o erro do item anterior. |
| Encerramento durante atualização | O processo encerra sem acesso nativo após o descarte e sem callbacks atualizando a janela fechada. |
| Diagnóstico no build normal | O menu copia um resumo útil durante a reprodução e logo após uma falha, com modo debug desligado. |
| Nenhuma mídia ou informação indisponível | A ação retorna uma mensagem clara, sem exceção, sem valores inventados e sem confundir “desconhecido” com zero. |
| Entrada com dados privados | Testes usam valores fictícios reconhecíveis em URL, query string, caminho, título e erro bruto. Nenhum desses valores aparece no texto copiado. |
| Erro de rede e erro de decodificação | O resumo apresenta a categoria observada. Buffering isolado não é apresentado como prova de falha de rede. |

Prefira fixtures locais e falhas simuladas para testes reproduzíveis. Quando houver Windows disponível, valide também a interação real com os controles do sistema e a área de transferência. Se o ambiente permitir testar apenas o build normal fora do pacote da Store, registre separadamente o que foi validado e o que ainda depende do pacote instalado.

## Entrega

- Implemente as duas melhorias e atualize a documentação da interface e do diagnóstico com o caminho do menu e um exemplo de saída usando dados fictícios.
- Preserve as políticas atuais de cache, reconexão e resolução de URLs. A retomada automática ou manual de vídeo interrompido é uma melhoria separada e fica fora desta alteração.
- Ao concluir, informe os arquivos principais alterados, os testes executados, a comparação antes/depois das leituras nativas e um exemplo do diagnóstico produzido pelo build normal. Identifique de forma explícita qualquer validação que dependa de Windows, SMTC ou pacote da Store e que não tenha sido executada.
