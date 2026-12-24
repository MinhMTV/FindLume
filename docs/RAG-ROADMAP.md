# Local RAG

## Why add it

Findlume's search engine already retrieves relevant text passages. Local retrieval-augmented generation (RAG) adds an optional local language model that can summarize those passages into an answer and point back to the source file and its document locator. This can save time when a question spans several notes or documents. Retrieval remains useful on its own and continues to work without a language model.

The model does not make the index complete or the answer authoritative. Answer quality depends on extraction quality, retrieval quality, model size and the available evidence. Users should inspect the linked passages for important decisions.

## Current desktop implementation

- The desktop can select a local `.gguf` answer model. There is no automatic model download and no paid API or server requirement.
- Questions retrieve up to 20 hybrid-search results. At most two passages per file and 8,000 characters are assembled as context.
- Inference runs on CPU with a 4,096-token context and up to six threads. A free-memory estimate is checked before loading; it is not an enforceable memory cap.
- The system prompt treats document text as untrusted evidence, disables tools and network use, and asks for numbered citations. The UI shows the retrieved source paths and locators alongside the answer.
- Answers without citations or with citation numbers outside the retrieved source list are replaced with up to three exact retrieved excerpts and their source numbers.
- Model weights are loaded lazily and reused while the app runs. The Web host exposes no RAG feature.

## Known limitations

The local model is user-selected and model quality, memory footprint, generation time and license vary. The current prompt is not a security boundary against a malicious model or prompt injection; Findlume therefore grants no model tools, network access or file-write API. Citation checking only validates that citation numbers exist in this request's retrieved source list. It does not prove that a cited passage supports each sentence. Retrieval has no relevance threshold yet, so weak matches can be presented as evidence. The configured Qwen3 0.6B Q4_0 GGUF is a lightweight CPU smoke model, not a quality recommendation: it loaded successfully but produced an invalid source number on the synthetic answer test, so Findlume now falls back to exact retrieved excerpts. A larger Qwen3 4B Q4_K_M is a stronger starting point when several GiB of RAM are available; its 2.5 GB model file alone is not the full runtime requirement.

## Next work

1. Evaluate several permitted local models for German and English answer accuracy, prompt injection resistance, citation precision, memory use and latency on synthetic cases.
2. Add retrieval confidence/no-answer behavior and verify that each cited passage supports its associated claim.
3. Measure generation resource use on representative hardware and make model/context settings more explicit.
4. Validate cancellation, model-load failure, corrupted GGUF, memory pressure and app shutdown on Windows.
5. Add a visible model license and checksum record before offering curated downloads.
