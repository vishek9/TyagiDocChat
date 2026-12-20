# How Retrieval-Augmented Generation Works (demo note)

Retrieval-Augmented Generation, usually shortened to RAG, combines a search
system with a language model. First, documents are split into smaller chunks
and indexed so relevant passages can be found quickly. When a user asks a
question, the system retrieves the most relevant chunks and passes them to the
model as context. The model then writes an answer grounded in those passages,
ideally with citations pointing back to the source documents.

RAG is useful because the knowledge can be updated by re-indexing documents,
without retraining the model. It also reduces hallucination, because answers
are based on retrieved evidence instead of only the model's memory.

Typical building blocks are a document loader, a chunking strategy, an
embedding model, a vector store, a retriever and a generator. This demo uses a
simple local TF-IDF index by default so it runs free, and can optionally call
Ollama or Azure OpenAI for generation.
