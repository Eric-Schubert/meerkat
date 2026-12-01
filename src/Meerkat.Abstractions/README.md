# DominiqueBoerner.Meerkat.Abstractions

The contracts a widget for [Meerkat](https://github.com/dominique-boerner/meerkat) implements, and
the theme of its shell. Meerkat is a desktop overlay for developers on Windows, built from widgets;
with this package you build a widget of your own as a plugin, without the source of Meerkat.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <ItemGroup>
    <!-- Meerkat brings the contracts itself, so they are built against but not copied. -->
    <PackageReference Include="DominiqueBoerner.Meerkat.Abstractions" Version="1.4.0" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

Every public class that implements `IOverlayWidget` becomes a widget. Build the project and copy its
output into a folder of the same name as the assembly below `%LocalAppData%\Meerkat\plugins`.

The template `DominiqueBoerner.Meerkat.Templates` creates such a project with a first widget:
`dotnet new install DominiqueBoerner.Meerkat.Templates`, then `dotnet new meerkat-plugin -n Acme.Deploys`.

[Building widgets](https://github.com/dominique-boerner/meerkat/blob/main/docs/building-widgets.md)
describes the interface, the services of the shell and the theme.

## Versions

The package carries the version of the contract, not of Meerkat. Meerkat loads a plugin built
against the same major version and a minor version up to its own.
