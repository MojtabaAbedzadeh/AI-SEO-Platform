# HTML page analysis

The isolated `AISEO.Crawler.Parsing` component converts fetched HTML into a deterministic SEO analysis model.

## Extracted signals

- Title, meta description, robots directives, document language and canonical URL.
- H1-H6 heading hierarchy and H1/H2 counts.
- Internal/external links, anchor text, rel and nofollow classification.
- Image URLs, alt text and missing/empty alt counts.
- Approximate visible word count, excluding script, style, noscript, template and SVG element text.
- HTTP status when supplied by the caller.

## Usage

```csharp
var parser = new HtmlPageParser();
var analysis = parser.Parse(
    Encoding.UTF8.GetString(fetchResult.Content!),
    fetchResult.FinalUri!,
    fetchResult.StatusCode);
```

The caller is responsible for decoding bytes according to the HTTP charset before calling Parse. Word count is a heuristic, not a language-aware tokenizer. Links and images are deduplicated by normalized URL, and URL fragments are removed.

This component does not crawl links, persist results, execute JavaScript, or make network requests.
