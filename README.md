# Save Migration Audit

A .NET 8 CLI that checks whether old save-schema versions can migrate to a current version by exactly one explicit route. It audits migration metadata, not save files or the transformations themselves.

```sh
dotnet run --project SaveMigrationAudit.csproj -- example.json --strict-edges
```

Supply UTF-8 JSON, optionally with a BOM. The manifest has integer `current`, a nonempty array `supported`, and an `edges` array of objects with integer `from` and `to`. Versions range from zero to 2,147,483,647. Every edge must move strictly forward and not overshoot the current version; duplicates, unknown fields and repeated keys are invalid. Listed start versions can include current (one zero-step route). Versions need not be consecutive. Retrograde edges, including cycles, are invalid. Limits are 2 MiB, 128 starts, 4,096 versions and 20,000 edges.

Deterministic JSON reports missing, unique and ambiguous routes in numeric order. Ambiguous starts show two concrete witnesses, selected by ascending destination, without enumerating all paths. A dead-end edge can be reached from a supported start but its target cannot reach current. An unused edge has no supported start that can reach its source. By default these two edge lists are advisory. Use `--strict-edges` to make either list fail CI.

Exit status: **0** pass, **1** graph violates the checks, **2** invalid manifest or command. Tests need Python 3.9+ and .NET 8: `python test_save_migration_audit.py`. All examples are synthetic. MIT licensed.
