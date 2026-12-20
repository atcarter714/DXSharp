# TemplateProject

Minimal DXSharp graphics application. Run `dotnet run -c Release`, or use `dotnet run -c Release -- --warp --frames=4` for bounded software rendering. Add --debug-gpu if Graphics Tools is installed. The scene owns the root signature and pipeline; the selected host owns frame submission and presentation. Shader source: Shaders/Triangle.hlsl.
