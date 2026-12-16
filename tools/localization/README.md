# Localization tools

For routine validation, follow the [localization guide](../../docs/developer/localization.md#validação-recomendada).
Run these additional scripts from the repository root. They use fixed paths.

## Checks

- `checks/check_bg_dups.py`
- `checks/find_dups.py`
- `checks/find_po_dups.py`
- `checks/find_po_dups2.py`

The first script checks `bg.po`. The other three inspect `zh_CN.po`. Use the standard validator to check all catalogs against `lang/source.pot`.

## Cleanup

- `cleanup/clean_bg_po.py`
- `cleanup/clean_bg_po_v2.py`
- `cleanup/clean_source_pot.py`

The first two scripts rewrite `lang/po/bg.po`. The last rewrites `lang/source.pot`.
Review the diff and validate the catalogs after cleanup.

## Reference

- `reference/msgattrib_help.txt`

This file stores the localized `msgattrib` help text used while working on gettext maintenance.
