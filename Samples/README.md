# Samples

`Tickets/T-XX/` holds one demo scene per implementation ticket, used for review. The release script ships them as the package samples (T-45).
Sample scripts have no assembly definition and compile into the project's default assembly, exactly like
imported package samples do.

`BakeProcessors/Editor/ChunkStatisticsBakeProcessor.cs` is a sample `IWorldBakeProcessor` (T-22) that logs per-chunk
bake statistics; switch it on with *Tools > Low Poly Worldbuilder > Samples > Log Chunk Statistics During Bake*.
