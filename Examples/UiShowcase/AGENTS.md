# Project code conventions

Use PascalCase (UpperCamelCase) for new or edited C# identifiers, regardless of
visibility: namespaces, types, methods, properties, events, fields (including
private, static, readonly and const fields), parameters, local variables, local
functions and lambda parameters.

- Use `MoveSpeed`, `Context`, `Entity` and `Index`; private fields use
  `DashboardContract`, without `_`, `m_` or `s_` prefixes.
- Use `this.MoveSpeed = MoveSpeed` when a parameter shadows an instance member.
- Keep conventional interface/type parameter names such as `IPlayable` and `TState`.
  The discard `_` is allowed.
- Preserve names required by overrides, external APIs, named arguments and existing
  serialized contracts (JSON keys, asset IDs, component/settings field IDs, etc.).
  Code naming does not change those contracts.

Runtime Modules reference only `SharpEngine.Runtime`. Use the engine's unified
project build entry point (`Tools/SharpEngineProject.ps1 -Command Build`).
