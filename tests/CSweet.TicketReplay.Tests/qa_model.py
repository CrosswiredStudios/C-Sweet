"""Translate the in-memory QA broker's messages and tool calls to the replay's local inference endpoint."""
import json


def completion_request(request, model):
    messages = []
    if request.get("instructions"):
        messages.append({"role": "system", "content": request["instructions"]})
    for message in request["messages"]:
        texts, calls, results = [], [], []
        for part in message.get("contents") or []:
            kind = part["kind"]
            if kind == "text":
                texts.append(part["text"])
            elif kind == "function_call":
                calls.append({"id": part["callId"], "type": "function", "function": {
                    "name": part["name"], "arguments": json.dumps(part.get("arguments") or {})}})
            elif kind == "function_result":
                result = part.get("result")
                results.append({"role": "tool", "tool_call_id": part["callId"],
                                "content": result if isinstance(result, str) else json.dumps(result)})
            elif kind != "reasoning":
                raise ValueError(f"Unsupported QA message content: {kind}")
        if not results or texts or calls:
            entry = {"role": message["role"], "content": "".join(texts) or message.get("text") or ""}
            if calls:
                entry["tool_calls"] = calls
            messages.append(entry)
        messages.extend(results)
    data = {"model": model, "messages": messages}
    if request.get("tools"):
        data["tools"] = [{"type": "function", "function": {"name": t["name"],
                          "description": t["description"], "parameters": t["jsonSchema"]}} for t in request["tools"]]
    for src, dst in [("maxOutputTokens", "max_tokens"), ("temperature", "temperature")]:
        if request.get(src) is not None:
            data[dst] = request[src]
    if request.get("responseSchema"):
        data["response_format"] = {"type": "json_schema", "json_schema": {
            "name": request.get("responseSchemaName") or "response", "schema": request["responseSchema"]}}
    return data


def broker_reply(body):
    choice = body["choices"][0]
    message = choice["message"]
    contents = []
    if message.get("content"):
        contents.append({"kind": "text", "text": message["content"]})
    for call in message.get("tool_calls") or []:
        fn = call["function"]
        contents.append({"kind": "function_call", "callId": call["id"], "name": fn["name"],
                         "arguments": json.loads(fn["arguments"])})
    return {"role": "assistant", "contents": contents, "finishReason": choice["finish_reason"],
            "inputTokenCount": body["usage"]["prompt_tokens"], "outputTokenCount": body["usage"]["completion_tokens"]}
