# Engineering principles

The concrete rules are in [CONVENTIONS.md](CONVENTIONS.md). This page keeps the principles behind them and the definition of done.

## Principles

- Modular monolith, with dependency inversion only at real external boundaries. No generic engine abstraction, service per class, microservices or ECS. Manual constructor injection is enough.
- Libraries never reference Godot. Binary parsing stays separate from asset conversion and UI. Logical resource names do not depend on the platform; case and encoding come from observed data.
- Explicit endianness, validated lengths and offsets, bounded allocations, exact reads and clear stream ownership. Unsupported, corrupt and missing are different errors. Every input is untrusted, mods included: never write outside the intended destination.
- Standard .NET first. A new dependency needs a reason and the maintainer's OK. Tests do not depend on Godot or on copyrighted assets; real files are used locally only.
- Small changes with clear acceptance tests and recorded sources. An AI-written parser, or two readers that agree, do not prove a format.
- Measure before caching, pooling, optimizing interop or adding threads.

## Definition of done

- Source and scope recorded; dependency boundary respected.
- Tests cover success and malformed or unsupported input, and were actually run.
- Real samples or evidence from the original game where they apply. Synthetic checks and compatibility with the original are reported separately.
- Limits documented. No original assets in the repository.
