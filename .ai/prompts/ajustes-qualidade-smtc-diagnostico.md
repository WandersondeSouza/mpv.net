# Ajustes de qualidade do SMTC e do diagnóstico da reprodução

Trabalhe no repositório **WandersondeSouza/mpv.net**. Implemente correções pequenas para Q01–Q05, com evidência antes e depois. A [auditoria de 02/12/2026](../../docs/quality/reports/2026-12-02-baseline.md) registra os resultados, os arquivos e a referência original `25ed7597`. Antes de editar, consulte `AGENTS.md`, confirme a branch e o diff atuais e revalide cada achado. Preserve quaisquer alterações locais.

## Lote 1 — Corrigir a amostra do diagnóstico

- **Q02 — Codec de faixa desativada.** Diferencie faixa deliberadamente desativada de propriedade temporariamente indisponível. Uma cópia de **Reprodução atual** depois de `aid=no` ou `vid=no` deve mostrar o campo correspondente como indisponível. Preserve a semântica da amostra da última reprodução quando o item for descarregado. Use o teste nativo de diagnóstico existente e acrescente casos com seleção, desativação e troca de item. Na reprodução original, o libmpv retornou `property unavailable` depois de `aid=no` e o texto copiado ainda mostrava `Áudio: aac`.
- **Q03 — Classificação da live independente do cache.** Com o resultado simulado do resolvedor `is_live=true` para o mesmo HTTP em loopback, a categoria do diagnóstico deve ser a mesma com cache automático ligado ou desligado. Reutilize os dados do resolvedor já disponíveis no ciclo de vida e limite a leitura ao item correspondente. Preserve a política de cache, a recuperação de lives e a precedência de opções explícitas. Use fallback conservador quando faltar evidência de live. Teste também uma página VOD, um HTTP de origem indeterminada e uma troca de item após uma live.
- **Q04 — Regra de origem de rede.** Compartilhe a decisão de quais origens exibem métricas de rede entre captura e formatação. Revise se `ClassifySource` pode concentrar a promoção para live e yt-dlp com os dados disponíveis. Prefira uma alteração local sem hierarquia nova.

## Lote 2 — Manter a cópia responsiva e proteger o ciclo de vida

- **Q01 — Leitura nativa no caminho da interface.** Faça a ação **Ajuda → Copiar diagnóstico da reprodução** conseguir copiar a amostra disponível mesmo quando o libmpv demora a responder. Examine tanto a captura quanto as chamadas de confirmação `idle-active` e `show-text`. Preserve a atualização dos valores disponíveis e deixe explícita a origem de amostras anteriores quando usada. Mantenha o acesso à área de transferência no STA e a confirmação condicionada ao sucesso. Reutilize os mecanismos de eventos, despacho e cancelamento existentes. Evite polling adicional, trabalho nativo avulso e esperas síncronas na janela.
- **Q05 — Testes direcionados.** Exercite a ação com uma fonte controlada que atrase ou falhe, a área de transferência indisponível, troca de item e fechamento com trabalho pendente. Preserve a geração do item no SMTC, a limpeza após fim e a proteção contra descarte. Verifique a miniatura e o SMTC nos caminhos tocados. Prefira testes determinísticos e um ensaio real da ação no Windows.

## Contratos e verificação

- Preserve o menu padrão e a presença da ação no menu personalizado. Mantenha as traduções, a lista de campos permitidos e a separação entre buffering, causa desconhecida e erro reportado. Use dados fictícios nos testes.
- Preserve o build normal e o empacotamento Store. Preserve a posição do SMTC com uma única leitura periódica para mídia que permite busca, os títulos ICY na mesma URL e a disponibilidade de botões por evento.
- Trate L01, a busca duplicada nos controles WPF do editor, em um lote próprio se essa área fizer parte da execução. Preserve comparação sem distinção de maiúsculas, valores ausentes e busca por nome, texto e ajuda. A comparação jscpd encontrou o mesmo clone antes e depois do trabalho do SMTC.
- Rode o build Release x64, a suíte xUnit, `git diff --check` e as verificações de localização quando houver mudança de texto. Recolha cobertura do diff com o mesmo escopo do baseline e compare as linhas da ação e do SMTC. Se a formatação apontar linhas tocadas, revise o diff e preserve a formatação legada fora do lote.
- Use a [validação operacional](../../docs/guia-operacional.md#testes-automatizados) e registre resultados separados para fixtures, Windows/SMTC e MSIX instalado. Informe as linhas e os testes que demonstram cada ajuste. Atualize a documentação existente para mudanças de comportamento.
