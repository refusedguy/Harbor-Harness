In the workspace directory there is a Python file `render.py`.

Replace the five-line body of `render` (from `lines = []` through
`return text`) with these two lines:

```python
    cleaned = [str(item).strip() for item in items if str(item).strip()]
    return "\n".join(cleaned)
```

Keep the `def render(items):` signature and the rest of the file unchanged.
Do not create any other files.
