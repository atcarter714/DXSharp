using TemplateProject;
using var device = DeviceOptions.Create( args );
uint result = ComputeWorkload.Run( device, File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "Compute.hlsl" ) ) );
Console.WriteLine( result );
DeviceOptions.Verify( device );
return result == 42 ? 0 : 1;
