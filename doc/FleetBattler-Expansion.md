# Fleet Battler expansion and logistics milestone

Playtest-driven direction: hard science fiction, physical navigation, sustainable expansion, industrial logistics, exploration and optional alien civilizations.

## Acceptance priorities

1. Extend the existing speed ladder to 256x, preserving bounded work and backlog. Report actual achieved simulation rate when the CPU budget limits warp.
2. Prevent progression deadlocks: display pilot failure reason and reserves, provide meaningful rescue/refuel options, make expedition prerequisites discoverable, and allow fleet-wide orders through the outliner. Validate a stranded scout recovery and a successful Proxima launch.
3. Upgrade fleet outliner with expandable group/ship rows, stable IDs, selection, counts, fuel/status, and fleet order dispatch.
4. Use a versioned offline astronomy catalogue (NASA Exoplanet Archive TAP, Gaia nearby stars, SIMBAD cross-identification). Preserve observed versus inferred/generated values, uncertainties, epochs, source IDs and units. Use true physical scales for non-Sol systems; avoid changing the meaning of existing save IDs without a migration.
5. Implement relativistic acceleration/cruise/deceleration with coordinate and proper time, drive constraints, energy/propellant feasibility, and a mission planner. Keep gameplay pacing explicit and independent of physical quantities.
6. Expand lunar and asteroid industrial production, progressively introduce local inventories, resource extraction/refining, cargo-owning freighters, tankers and logistics stations. Avoid removing aggregate income before physical logistics is playable.
7. Introduce independent modular orbital stations, heliocentric construction, and Lagrange-region station keeping. Distinguish stable and unstable locations. Add configurable civilian hull designs, propulsion, tankage, dry/wet mass and mission capabilities.
8. Improve consistent UI icon atlas and galaxy navigation, rare science anomalies, discovery chains, and optional seeded alien factions with primitive-to-advanced development. Real astronomy and fictional discoveries must remain distinguishable.

## SDK demonstration

Use SoA entity stores and independent batch jobs. Add generic bounded request production, GPU append/counters, indirect execution and persistent particle pools for Fleet Battler VFX; reuse request patterns for animation and IK in CharacterLab. Preserve CPU authority and explicit resource ownership. Do not force independent GPU queues into frame-integrated rendering.

## Qualification

Keep SDK and gameplay CI independently visible. Add deterministic tests for fleet orders, rescue, fuel transfer, resource conservation, station placement, physical orbital scales, catalogue parsing, relativistic trip calculations and seeded discoveries. Measure achieved warp and GPU workloads separately from correctness. No arbitrary test loosening.

The first patch extends the speed ladder and backlog bounds; remaining items are planned, not implemented.
