# Security policy

## Secret handling

Audit findings and repair previews may contain sensitive source excerpts. Keep SARIF, repair reports, and `*.actions.jsonl` files local unless they have been reviewed and sanitized. Action journals can contain inserted source text because replay requires exact edit spans.

## Suppressions

Every entry in `suppressions.json` must name a rule and path glob, explain the evidence, identify an owner, and expire on a future UTC date. Expired or incomplete entries fail the audit. Do not suppress the process-execution rule by default.

## Reporting

Report suspected vulnerabilities through the repository owner's private disclosure channel. Do not include credentials or production data in public issues.
