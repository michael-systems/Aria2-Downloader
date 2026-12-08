# Third-party notices

## aria2

Copyright (C) 2006, 2019 Tatsuhiro Tsujikawa.

The MIT license in this repository applies to the Windows Forms wrapper. The wrapper starts the independently obtained `aria2c.exe` executable and communicates through aria2's documented JSON-RPC API on the loopback interface. The repository and its release archive contain the wrapper. Obtain the engine, including its original notices and the licenses for the versions you use, from the upstream project. aria2 is licensed under the GNU General Public License, version 2 or later, with the exception stated in the upstream materials.

- [Original aria2 project and its source code](https://github.com/aria2/aria2)
- [Official binaries and source archives for aria2 1.37.0](https://github.com/aria2/aria2/releases/tag/release-1.37.0)
- [Upstream COPYING](https://github.com/aria2/aria2/blob/release-1.37.0/COPYING)
- [Upstream AUTHORS](https://github.com/aria2/aria2/blob/release-1.37.0/AUTHORS)
- [Upstream OpenSSL license notice](https://github.com/aria2/aria2/blob/release-1.37.0/LICENSE.OpenSSL)
- [Upstream Windows build recipe](https://github.com/aria2/aria2/blob/release-1.37.0/Dockerfile.mingw)

Keep the upstream `COPYING`, copyright and dependency notices with the downloaded aria2 package. The update checker retrieves aria2 from its official release on GitHub. That download remains subject to the upstream terms.

## Build and runtime tools

The build script obtains the Microsoft C# compiler and .NET Framework 4.8 reference assemblies directly from NuGet. See each package for its license and notices. These packages are build-time inputs. Windows Forms and the .NET Framework runtime are supplied by Windows.

- [Microsoft.Net.Compilers.Toolset 4.14.0](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/4.14.0)
- [Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3](https://www.nuget.org/packages/Microsoft.NETFramework.ReferenceAssemblies.net48/1.0.3)
