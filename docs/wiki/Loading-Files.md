# Loading Files

A script can load a C# file with a `#load` directive. This lets several scripts share the same setup: the
assemblies they reference, the namespaces they import, and variables they all use.

```csharp
#load "../MyProject/netpad.csx"

db.Customers.Where(c => c.IsActive).Dump();
```

`#load` directives go at the top of the script, before its code. `using` directives can come before or after them.
A `#load` directive can be inside `#if` and `#endif`, to load a file only in some builds: `#if DEBUG` loads it when
the script runs without optimizations.

## What a loaded file can have

A loaded file is plain C#, and can have:

* `#r "path"` directives that reference an assembly file, or a folder of assemblies such as the build output of a
  project. A referenced assembly brings along the NuGet packages its `.deps.json` file says it depends on. `#r` takes
  a path, not the name of an assembly: `#r "System.Net.Http"` is an error unless a folder by that name is next to the
  loaded file.
* `using` directives, which the script then has too.
* Statements, such as declarations of variables or local functions. They run before the script's own code, as if they
  were written where the `#load` directives are, so the script can use the variables they declare.

```csharp
// netpad.csx
#r "MyProject.Data/bin/Debug/net10.0"

using MyProject.Data;
using Microsoft.EntityFrameworkCore;

var context = new ShopContext(
    new DbContextOptionsBuilder<ShopContext>().UseSqlite("Data Source=shop.db").Options);
var db = context;
```

A loaded file cannot:

* load other files with `#load`
* reference a NuGet package with `#r "nuget: ..."`: reference the package in the script instead, or the assembly of a
  project that depends on it
* declare types or namespaces
* have other preprocessor directives, such as `#if` or `#nullable`
* have a string that spans lines, such as a verbatim or raw string literal with a line break in it

## Paths

A path is either a full path, a path that starts with `~/` for your home directory, or a path relative to the folder the
script is saved in. A script that has not been saved yet can only load a file by its full path. Paths in `#r`
directives are relative to the folder of the loaded file.

## Errors

A file that cannot be loaded is reported as an error on the line of its `#load` directive, with the reason. An error in
a loaded file is reported on that line too, with "In a file loaded with #load" before it.

## Changes

A script picks up changes to the files it loads, and to the assemblies they reference, the next time it runs. The
editor picks them up as soon as a loaded file is saved.
