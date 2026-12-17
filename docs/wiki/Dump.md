# Data Dumping

Use the powerful `Dump()` method to visualize almost any object or value in the output pane.

## Usage

Use the `.Dump()` extension method:

```csharp
"some text".Dump();
DateTime.Now.Dump();
new MyClass().Dump();
new List<MyClass> { new MyClass() }.Dump();
```

You can alternatively use the `Util` class:

```csharp
Util.Dump(new MyClass());
```

`Dump()` returns the object/value being dumped

```csharp
var personsOver30 = Persons.Where(p => p.Age > 30).Dump();
```

`Dump()` is chainable

```csharp
var names = Persons
  .Where(p => p.Age > 30)
  .Dump()
  .Select(p => p.Name);
```

## Parameters

The `Dump()` method has the following optional parameters.

`title`: shows a title text above the output.

```csharp
Persons.Where(p => p.Age > 30).Dump("Persons above the age of 30");
```

`css`: CSS class(es) to add to the output. You can use any Bootstrap v5 classes.

```csharp
Logs.Where(l => l.Level == "WRN").Dump(css: "card text-bg-warning w-25");
```

> :bulb: You can also define your own CSS classes in `Settings > Styles` and use them here!

`clear`: removes the output after the specified number of milliseconds.

```csharp
while (true)
{
    Stocks.First(s => s.Name == "AAPL").Dump(clear: 2000);
    await Task.Delay(2010);
}
```

`code`: syntax-highlight an output string using the specified language code.

```csharp
"""
<root>
  <list>
    <item>Airplane</item>
    <item>Broom</item>
    <item>Carpet</item>
  </list>
</parent>
""".Dump(code: "xml");
```

This is powered by the excellent [highlight.js](https://github.com/highlightjs/highlight.js) library which supports an
exhaustive [list of languages](https://github.com/highlightjs/highlight.js?tab=readme-ov-file#supported-languages). You
can also just use `auto` which will auto-detect the language.

## Updating Output In Place

Every call to `Dump()` adds new output. To change output that is already shown, dump a `DumpContainer` and
change its content afterward:

```csharp
var progress = new DumpContainer().Dump("Progress");

for (int i = 1; i <= 100; i++)
{
    progress.Content = $"Processed {i} of 100";
    await Task.Delay(50);
}

progress.Content = "Done";
```

The content of a container can be anything you can `Dump()`:

```csharp
var latest = new DumpContainer("Waiting for data...").Dump("Latest orders");

while (true)
{
    latest.Content = Orders.OrderByDescending(o => o.Date).Take(10).ToArray();
    await Task.Delay(5000);
}
```

| Member                                     | Description                                                                  |
|--------------------------------------------|------------------------------------------------------------------------------|
| `Content`                                  | Gets or sets what the container shows. Set to `null` to show nothing.         |
| `UpdateContent(content, appendToExisting)` | Same as setting `Content`, optionally keeping what is already shown.         |
| `AppendContent(content)`                   | Adds content below what the container already shows.                         |
| `ClearContent()`                           | Empties the container.                                                       |
| `Refresh()`                                | Dumps the current content again, after you changed an object it shows.      |
| `Style`                                    | CSS declarations applied to the container, ex: `"color: green"`.             |

A container can also be part of another object, which makes it possible to update a single cell of a table:

```csharp
var jobs = new[] { "Import", "Transform", "Export" }
    .Select(name => new { Name = name, Status = new DumpContainer("Pending") })
    .ToArray()
    .Dump("Jobs");

foreach (var job in jobs)
{
    job.Status.Content = "Running...";
    await Task.Delay(1000);
    job.Status.Style = "color: green";
    job.Status.Content = "Done";
}
```

> :bulb: A container does not count against the output limit of a script when its content is replaced, only
> when content is appended to it.

When a script runs in the [CLI](/wiki/CLI), output that was already written cannot change. A container that
is dumped on its own prints its content, and each update is printed as new output. A container inside another
object shows the content it had when the object was dumped; its updates are printed as new output only when
the output format is HTML.

## Slow Sequences

When you dump a sequence that takes a while to produce its items, its rows are added to the output as the items are
read, so you don't have to wait for the sequence to end to see them. The item count grows along with the rows and is
followed by `…` until the sequence ends.

```csharp
Counter().Dump();

static IEnumerable<int> Counter()
{
    for (int i = 0; i < 100; i++)
    {
        yield return i;
        Thread.Sleep(100);
    }
}
```

`Dump()` still returns only once the whole sequence has been read. Anything dumped while it is being read, like output
from within the sequence itself, is shown below it.

## Media Files

To dump media files, use the built-in `Image`, `Audio` and `Video` types from the `NetPad.Media` namespace.

```csharp
using NetPad.Media;

new Image("/path/to/image/png").Dump();
Image.FromPath("/path/to/image.png").Dump();
Image.FromUri(new Uri("https://web.com/image.png")).Dump();
Image.FromBase64("data:image/png;base64,/9j/4AAQSkZJRgABAQAA...").Dump();
Image.FromBytes(File.ReadAllBytes("/path/to/image.png"), "image/png").Dump();

// Same thing for Audio and Video classes
Audio.FromPath(...).Dump();
Video.FromPath(...).Dump();
...
```

> **Caution:** using the `FromBytes` method will internally convert the source to a Base64 string and is provided as a
> convenience method.

#### Sizing

Media files will be rendered in their original size, but you can specify display size using the `DisplayWidth` and
`DisplayHeight` properties:

```csharp
new Image("/path/to/img.png")
{
    DisplayWidth = "128px",
    DisplayHeight = "128px"
}.Dump();
```

Or using extension methods:

```csharp
// Individually
Image.FromPath("/path/to/img.png")
  .WithDisplayWidth("100%");
  .WithDisplayHeight("400px");

// Together
Image.FromPath(imageFile).WithDisplaySize("100%", "400px");
```

#### Methods

`Image`, `Audio` and `Video` inherit from the `MediaFile` base class which has these utlitiy methods:

```csharp
var image = Image.FromPath("/path/to/image.png");

// Opens the file with the default application and immediately returns.
image.Open();

// Opens the file with the default application and waits for it to exit.
image.OpenAndWait();
```

## HTML

**Functionality is a bit basic right now, but will be expanded.**

You can dump HTML and create your own interactive views.

```csharp
TextNode.RawText("<h1>Heading 1</h1>").Dump();
```

You need to add the following namespaces to your script:

```csharp
O2Html
O2Html.Dom
```

> :bulb: More documentation and examples will be added soon. Advanced scenarios like JS interop and Blazor support are
> planned.

### Examples

#### Dump raw HTML:

```csharp
TextNode.RawText("""
<div class="card" style="width: 300px" id="myCard">
  <img src="https://raw.githubusercontent.com/dotnet/brand/main/logo/dotnet-logo.svg" class="card-img-top">
  <div class="card-body">
    <h4 class="card-title text-dark">Got .NET?</h5>
    <h5 class="card-title placeholder-glow">
      <span class="placeholder col-6"></span>
    </h5>
    <p class="card-text placeholder-glow">
      <span class="placeholder col-7"></span>
      <span class="placeholder col-4"></span>
      <span class="placeholder col-4"></span>
      <span class="placeholder col-6"></span>
      <span class="placeholder col-8"></span>
    </p>
    <a class="btn btn-warning col-6" href="https://dotnet.microsoft.com/en-us/download" target="_blank">Download Now!</a>
  </div>
</div>
""").Dump();

TextNode.RawText("""
<script>
  (function() {
      setTimeout(() => document.querySelector("#myCard a.btn-warning").classList.replace("btn-warning", "btn-primary"), 2000);
  })();
</script>
""").Dump();
```

You can also use the `Util` class:

```csharp
Util.RawHtml("<h1>Heading 1</h1>");
```

#### Use a fluent API to construct and dump an `Element`:

```csharp
new Element("div").AddClass("badge bg-info").AddText("Hello World!").Dump();
```

#### Build an interactive `form`:

```csharp
var form = new Element("form")
    .SetAttribute("type", "submit")
    .SetAttribute("onsubmit", "return false;")
    .SetAttribute("style", "max-width: 300px; padding: 1rem; border: 2px solid grey; border-radius: 3px");

form.AddAndGetElement("label")
    .AddClass("form-label")
    .SetAttribute("for", "firstName")
    .AddText("First Name");

form.AddAndGetElement("input")
    .SetId("firstName")
    .AddClass("form-control")
    .SetAttribute("type", "text")
    .SetAttribute("placeholder", "Your first name...");

form.AddAndGetElement("button")
    .SetId("submit-btn")
    .AddClass("btn btn-primary mt-3")
    .AddText("<i class=\"fa fa-solid fa-search\"></i> Submit");

form.AddDivider()
    .AddAndGetElement("p")
    .AddClass("m-3")
    .AddChild(HtmlSerializer.Serialize(new { Name = "John Doe", Age = 35 }));

form.Dump();

TextNode.RawText("""
<script>
  (function() {
      document.getElementById("submit-btn").addEventListener("click", () => {
        const name = document.getElementById("firstName").value;
        if (!name) {
            alert("Please enter your name.");
            return;
        }
        alert("Submitted. Thank you, " + name + "!");
      });
  })();
</script>
""").Dump();
```

#### Create an HTML document from scratch and render it inside an `iframe`:

```csharp
// Let's start by creating our HTML document
var document = new HtmlDocument();

document.AddStyle("""body {font-family: "Ubuntu"; background: #eee}""");

document.Body
    .AddChild(new Element("h1").AddText("Welcome!"))
    .AddAndGetElement("p").AddText("..from beyond the iFrame.");

// Then add an iframe to host our document inside of, and some JavaScript to load it
TextNode.RawText("""<iframe id="foo"></iframe>""").Dump();

TextNode.RawText($$"""
<script>
(function() {
    const iframe = document.getElementById('foo'),
        iframedoc = iframe.contentDocument || iframe.contentWindow.document;

    iframedoc.body.innerHTML = '{{document.ToHtml()}}';
})();
</script>
""").Dump();

// Let's also print out our HTML to take a look at it
document.ToHtml(O2Html.Formatting.Indented).Dump("HTML", code: "html");
```

## `Span<T>` and `ReadOnlySpan<T>`

Dumping `Span<T>` and `ReadOnlySpan<T>` values only works if you dump the Span directly. If the Span is a nested value
inside a collection or object, only basic info about the Span will be rendered.

```csharp
var span = new Span<byte>();
span.Dump(); // will show Span contents

var myObject = new MyObject
{
    SpanProperty = new Span<byte>() // will show basic info about this Span
}.Dump();
```

## Customizing `Dump()`

### Settings

You can control some of the functionality behind `Dump()` from settings.

#### Serialization Depth

When dumping objects there is a limit on how deep the serialization will go. This setting can be configured
in <kbd><kbd>Settings</kbd> > <kbd>Results</kbd> > <kbd>Serialization</kbd> > <kbd>Max Depth</kbd></kbd>.

#### Collection Length

When dumping collections there is a limit on how many items from the collection will be serialized. This setting can be
configured in <kbd><kbd>Settings</kbd> > <kbd>Results</kbd> > <kbd>Serialization</kbd> > <kbd>Max Collection
Length</kbd></kbd>.

!> Setting these properties to a large number might cause performance problems.

### What a Type Is Dumped As

By default, an object is dumped as a table of its properties. A small, value-like type often reads better as one line of
text. You can choose what values of a type are dumped as, and it applies wherever such a value is dumped: on its own, as a
property, or as an item of a collection.

For a type you own, add a `ToDump()` method. Return a string to dump the value as text, or any other object to dump that
object in its place:

```csharp
record Money(decimal Amount, string Currency)
{
    object ToDump() => $"{Amount:N2} {Currency}";
}

record OrderLine(string Sku, int Quantity, Money Price);

lines.Dump(); // The Price column shows "12.50 EUR", not a nested table
```

`ToDump()` is found by its name, so the type does not need to reference NetPad, and it can be private. A type that has a
`ToDump()` method for LINQPad works the same way in NetPad.

For a type you don't own, register a rule in your script. It applies until the script ends:

```csharp
Util.DumpTypeAsString<IPAddress>();                           // Dumped as its ToString()
Util.DumpTypeAsString<Version>(v => $"v{v.Major}.{v.Minor}"); // Dumped as the text you return
Util.DumpTypeAs<HttpResponseMessage>(r => new { r.StatusCode, r.ReasonPhrase });
```

A rule applies to the type and to types derived from it, and can be registered for an interface. For a value, the rule
registered for its own type applies, or else the one for its nearest base class, or else the one for an interface it
implements (the one registered last if there are several), or else its `ToDump()` method.

- A collection of such a type is shown with one column, one value per row.
- What is returned is itself dumped as its own type's rule says, unless it is of the same type as the value.
- An HTML node that is returned, such as `TextNode.RawText("<b>12.50</b> EUR")`, is shown as HTML.
- If `ToDump()` or a rule throws, what it threw is shown in place of the value, and the rest of the output is still
  shown.

!> In the console output of the [CLI](/wiki/CLI), a property or a collection item is matched to a rule by the type it is
declared as, not by the type of its value.