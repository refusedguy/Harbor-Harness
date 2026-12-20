def render(items):
    lines = []
    for item in items:
        lines.append(str(item))
    text = "\n".join(lines)
    return text


def header(name):
    return f"# {name}"
