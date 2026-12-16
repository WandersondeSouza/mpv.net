# Qualidade de código — mpv.net

Os relatórios registram a revisão e o ambiente de cada auditoria. Consulte
os resultados por data antes de comparar métricas entre versões.

- [15/12/2026](reports/2026-12-15-baseline.md)
- [02/12/2026](reports/2026-12-02-baseline.md)
- [13/11/2026](reports/2026-11-13-baseline.md)

## Procedimento

- Prompt mestre: [code-quality-master.md](../../.agents/prompts/code-quality-master.md)
- Skill: [SKILL.md](../../.agents/skills/code-quality-auditor/SKILL.md)
- Regras de agentes: [AGENTS.md](../../AGENTS.md)
- Workflow informativo: [code-quality-audit.yml](../../.github/workflows/code-quality-audit.yml)

## Escopo

Revise o ciclo de vida do player, chamadas nativas por P/Invoke, eventos de
WinForms e WPF, processos auxiliares como yt-dlp e cache de streaming.
Confira a compatibilidade com as opções e os comandos do mpv.

## Métricas a coletar

| Métrica | Fonte/definição | Meta inicial para código novo |
| --- | --- | --- |
| Duplicação | SonarQube/jscpd ou ferramenta versionada; reportar exclusões | <=3% |
| Cobertura | Relatório de testes por módulo + diff coverage quando disponível | >=80% da lógica testável modificada |
| Issues severidade crítica | Analisadores/validação manual | 0 novos |
| Vulnerabilidades altas/críticas | SAST e dependências; triagem | 0 novas |
| Complexidade | Analisador específico; p95, máximo e localização | Tendência sem piora injustificada |
| Código suspeito de desuso | Busca de referências + reflexão/registro dinâmico | Revisão humana obrigatória |
| Dívida técnica | Issues confirmadas por módulo, tendência | Redução incremental |

## Relatórios de baseline
Após executar a auditoria, registre os resultados em `reports/YYYY-MM-DD-baseline.md`. Incluir commit, branch, runner, versões, comandos, exit codes, métricas e achados com arquivo:linha. Não editar um relatório antigo para adequá-lo a resultado novo. Diferenciar _configurado_, _executado_ e _validado_.

## Segurança e implantação
Não publicar segredos, logs completos de clientes ou URLs privadas. O CI é inicialmente não bloqueante. Após coleta de baseline e triagem, pode-se propor Quality Gate e SonarQube/Qodana em PR distinto, com autorização e verificação de licenciamento/permissões.
