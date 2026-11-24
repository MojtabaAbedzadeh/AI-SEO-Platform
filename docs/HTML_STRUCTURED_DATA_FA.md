# Social metadata and structured data extraction

The HTML parser also extracts metadata commonly used by search engines and social platforms.

## Social metadata
- Open Graph title, description and image.
- Twitter title, description and image.
- Relative image URLs are resolved against the final page URL.

## Internationalization
- Alternate-language links with `rel=alternate`, `hreflang` and `href`.
- Relative URLs are resolved and duplicate language/URL pairs are removed.

## Structured data
- JSON-LD script blocks are parsed as JSON.
- The original JSON text and discovered `@type` values are retained.
- Root objects, arrays and `@graph` are supported.
- Invalid JSON-LD blocks are ignored without failing the HTML page parse. Reporting schema validation errors against Schema.org vocabularies is a separate future capability.

## Tests

```powershell
dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release
```
