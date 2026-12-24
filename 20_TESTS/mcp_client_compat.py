"""Client result fields by their mcp 1.x or 2.x spelling.

`requirements.txt` pins 1.x and the server also starts on 2.x, so the tests that talk to it over stdio
have to read either: 2.x renamed the camelCase attributes of the client objects.
"""
from __future__ import annotations


def _field(obj, v1: str, v2: str):
    return getattr(obj, v1) if hasattr(obj, v1) else getattr(obj, v2)


def failed(result) -> bool:
    return bool(_field(result, "isError", "is_error"))


def answer(result):
    """The value the tool returned; a list or a scalar arrives wrapped as {"result": value}."""
    assert not failed(result), result.content
    data = _field(result, "structuredContent", "structured_content") or {}
    return data.get("result", data)


def server_name(info) -> str:
    return _field(info, "serverInfo", "server_info").name


def hints(tool) -> dict:
    """What the server declares about a tool; None where it declares nothing."""
    notes = tool.annotations
    return {name: None if notes is None else _field(notes, v1, name) for name, v1 in (
        ("read_only_hint", "readOnlyHint"), ("destructive_hint", "destructiveHint"),
        ("idempotent_hint", "idempotentHint"), ("open_world_hint", "openWorldHint"))}
