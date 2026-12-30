using System.Text;

namespace Tactus.Core.Steam;

public sealed class VdfNode
{
    private readonly List<VdfNode> _children = [];
    private readonly Dictionary<string, VdfNode> _childrenByName = new(StringComparer.OrdinalIgnoreCase);

    public VdfNode(string name, string? value = null, bool isObject = false)
    {
        Name = name;
        Value = value;
        IsObject = isObject;
    }

    public string Name { get; }
    public string? Value { get; }
    public bool IsObject { get; }
    public IReadOnlyList<VdfNode> Children => _children;

    internal void AddChild(VdfNode child)
    {
        _children.Add(child);
        _childrenByName[child.Name] = child;
    }

    public VdfNode? GetChild(string key)
    {
        if (string.IsNullOrEmpty(key))
            return null;

        return _childrenByName.TryGetValue(key, out var child) ? child : null;
    }

    public string? GetString(string key)
    {
        var child = GetChild(key);
        return child is { IsObject: false } ? child.Value : null;
    }

    public VdfNode? GetByPath(params string[] keys)
    {
        VdfNode? current = this;
        foreach (var key in keys)
        {
            if (current is null)
                return null;
            current = current.GetChild(key);
        }

        return current;
    }

    public string? GetStringByPath(params string[] keys)
    {
        var node = GetByPath(keys);
        return node is { IsObject: false } ? node.Value : null;
    }
}

public sealed record VdfParseResult(VdfNode Root, bool HasErrors, string? ErrorMessage);

public static class ValveVdfParser
{
    private const int MaxDepth = 64;

    public static VdfParseResult ParseFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new VdfParseResult(new VdfNode(string.Empty, isObject: true), true, "File not found.");

        try
        {
            var text = File.ReadAllText(filePath, Encoding.UTF8);
            return Parse(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or NotSupportedException)
        {
            return new VdfParseResult(new VdfNode(string.Empty, isObject: true), true, ex.Message);
        }
    }

    public static VdfParseResult Parse(string? content)
    {
        var root = new VdfNode(string.Empty, isObject: true);
        if (string.IsNullOrEmpty(content))
            return new VdfParseResult(root, false, null);

        var parser = new ParserState(content);
        parser.ParseBlock(root, isRoot: true, depth: 0);
        return new VdfParseResult(root, parser.HasErrors, parser.ErrorMessage);
    }

    private enum TokenKind
    {
        Eof,
        String,
        OpenBrace,
        CloseBrace
    }

    private readonly record struct Token(TokenKind Kind, string Value);

    private sealed class ParserState
    {
        private readonly string _text;
        private int _pos;
        private Token? _peeked;

        public ParserState(string text)
        {
            _text = text;
            if (_text.Length > 0 && _text[0] == '\uFEFF')
                _pos = 1;
        }

        public bool HasErrors { get; private set; }
        public string? ErrorMessage { get; private set; }

        public void ParseBlock(VdfNode parent, bool isRoot, int depth)
        {
            if (depth > MaxDepth)
            {
                RecordError("Maximum VDF nesting depth exceeded.");
                return;
            }

            while (true)
            {
                var token = PeekToken();
                if (token.Kind == TokenKind.Eof)
                {
                    if (!isRoot)
                        RecordError("Unexpected end of file before closing '}'.");
                    return;
                }

                if (token.Kind == TokenKind.CloseBrace)
                {
                    NextToken();
                    if (!isRoot)
                        return;

                    RecordError("Unexpected '}' at root level.");
                    continue;
                }

                if (token.Kind == TokenKind.OpenBrace)
                {
                    NextToken();
                    RecordError("Unexpected '{' without preceding key.");
                    var anonymous = new VdfNode(string.Empty, isObject: true);
                    ParseBlock(anonymous, isRoot: false, depth + 1);
                    continue;
                }

                var keyToken = NextToken();
                var next = PeekToken();

                if (next.Kind == TokenKind.OpenBrace)
                {
                    NextToken();
                    var childObj = new VdfNode(keyToken.Value, isObject: true);
                    ParseBlock(childObj, isRoot: false, depth + 1);
                    SkipOptionalConditionToken();
                    parent.AddChild(childObj);
                }
                else if (next.Kind == TokenKind.String)
                {
                    var valToken = NextToken();
                    SkipOptionalConditionToken();
                    parent.AddChild(new VdfNode(keyToken.Value, valToken.Value, isObject: false));
                }
                else
                {
                    RecordError($"Expected value or '{{' after key '{keyToken.Value}'.");
                    if (next.Kind == TokenKind.Eof)
                        return;
                    if (next.Kind == TokenKind.CloseBrace && !isRoot)
                    {
                        NextToken();
                        return;
                    }
                }
            }
        }

        private void SkipOptionalConditionToken()
        {
            var next = PeekToken();
            if (next.Kind == TokenKind.String &&
                next.Value.Length >= 2 &&
                next.Value[0] == '[' &&
                next.Value[^1] == ']')
            {
                NextToken();
            }
        }

        private Token PeekToken()
        {
            _peeked ??= ReadNextToken();
            return _peeked.Value;
        }

        private Token NextToken()
        {
            if (_peeked.HasValue)
            {
                var token = _peeked.Value;
                _peeked = null;
                return token;
            }

            return ReadNextToken();
        }

        private Token ReadNextToken()
        {
            SkipWhitespaceAndComments();

            if (_pos >= _text.Length)
                return new Token(TokenKind.Eof, string.Empty);

            var ch = _text[_pos];
            if (ch == '{')
            {
                _pos++;
                return new Token(TokenKind.OpenBrace, "{");
            }

            if (ch == '}')
            {
                _pos++;
                return new Token(TokenKind.CloseBrace, "}");
            }

            if (ch == '"')
                return new Token(TokenKind.String, ReadQuotedString());

            return new Token(TokenKind.String, ReadUnquotedString());
        }

        private void SkipWhitespaceAndComments()
        {
            while (_pos < _text.Length)
            {
                var ch = _text[_pos];
                if (char.IsWhiteSpace(ch))
                {
                    _pos++;
                    continue;
                }

                if (ch == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                {
                    _pos += 2;
                    while (_pos < _text.Length && _text[_pos] != '\n')
                        _pos++;
                    continue;
                }

                break;
            }
        }

        private string ReadQuotedString()
        {
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _text.Length)
            {
                var ch = _text[_pos++];
                if (ch == '"')
                    return sb.ToString();

                if (ch == '\\')
                {
                    if (_pos >= _text.Length)
                    {
                        RecordError("Unterminated escape sequence in quoted string.");
                        sb.Append('\\');
                        return sb.ToString();
                    }

                    var escaped = _text[_pos++];
                    sb.Append(escaped switch
                    {
                        '"' => '"',
                        '\\' => '\\',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => escaped
                    });
                }
                else
                {
                    sb.Append(ch);
                }
            }

            RecordError("Unterminated quoted string.");
            return sb.ToString();
        }

        private string ReadUnquotedString()
        {
            var start = _pos;
            while (_pos < _text.Length)
            {
                var ch = _text[_pos];
                if (char.IsWhiteSpace(ch) || ch == '{' || ch == '}' || ch == '"')
                    break;
                if (ch == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                    break;
                _pos++;
            }

            return _text[start.._pos];
        }

        private void RecordError(string message)
        {
            HasErrors = true;
            ErrorMessage ??= message;
        }
    }
}
