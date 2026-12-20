using TemplateProject;
using var device = DeviceOptions.Create( args );
Console.WriteLine( device.AdapterName );
DeviceOptions.Verify( device );
