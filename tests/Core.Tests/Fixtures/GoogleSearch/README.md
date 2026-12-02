# Google Search response fixtures

These are response `bodySegments` copied without changes from Google's
[Apache-2.0 licensed](LICENSE) dotnet-genai recordings at commit
`d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb`, the source commit of Google.GenAI 2.2.0.

Source: https://github.com/googleapis/dotnet-genai/tree/d388e083a6a4a7a9e4bcfa69a07090e66ed8e3bb/Google.GenAI.E2E.Tests/Recordings

`gemini.json` and `vertex.json` come from
`GenerateContentToolsTest.GenerateContentGoogleSearch{Gemini,Vertex}Test.json`.
The `-stream` files come from
`GenerateContentStreamToolsTest.GenerateContentStreamGoogleSearch{Gemini,Vertex}Test.json`.
Requests, credentials, and HTTP headers are excluded. Tests replay these bodies
through the installed SDK with fixed test credentials and no live service calls.
