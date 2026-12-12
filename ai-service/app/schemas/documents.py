from pydantic import BaseModel


class ChunkOut(BaseModel):
    index: int
    text: str
    section_title: str | None
    page_number: int | None
    page_end: int | None
    char_count: int


class ExtractResponse(BaseModel):
    file_name: str
    page_count: int | None
    block_count: int
    char_count: int
    warnings: list[str]
    chunker_version: int
    chunks: list[ChunkOut]


class IngestChunk(ChunkOut):
    embedding: list[float]
    truncated: bool  # the text was longer than the model's token limit; the vector covers the start only


class IngestResponse(BaseModel):
    file_name: str
    page_count: int | None
    char_count: int
    warnings: list[str]
    chunker_version: int
    embedding_model: str
    dimensions: int
    chunks: list[IngestChunk]
