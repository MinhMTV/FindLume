# v0.2.0 release candidate checklist

Status: **not ready**. This checklist is local and does not create a tag or release.

- [x] Release build and test suite pass on Windows.
- [x] Real E5-small CPU inference passes with verified model and tokenizer hashes.
- [x] HTTP smoke covers keyword, semantic, hybrid, PDF page locators, and all four MCP tools.
- [x] Browser search, preview, filename lookup, and a 390 px layout were checked.
- [x] Evaluation runner uses 101 generated documents and 50 fixed labels; JSON and CSV were recorded.
- [x] `dotnet publish src/Findlume.Web -c Release` succeeds on Windows.
- [ ] Run the Linux CI job and Linux model inference.
- [ ] Build and start Docker Compose with persistent data and read-only documents.
- [ ] Complete API/OpenAPI and request-limit coverage.
- [ ] Review local-process and container network boundaries; the custom header is not authentication.
- [ ] Test malformed/encrypted PDF handling, inaccessible directory behavior, queue saturation, cancellation, and model coverage transitions.
- [ ] Measure peak RAM and repeat retrieval evaluation on documented Windows and Linux hardware.
- [ ] Verify a clean checkout install using only the public documented steps.

Do not call this build a public beta until the unchecked release blockers are closed and reviewed.
