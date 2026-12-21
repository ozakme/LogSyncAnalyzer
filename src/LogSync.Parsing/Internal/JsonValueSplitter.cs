using System.Text;

namespace LogSync.Parsing.Internal;

/// <summary>Ham JSON değeri; <see cref="LooksLikeJson"/> false ise JSON olmayan bir satırdır.</summary>
internal readonly record struct JsonChunk(string Text, bool LooksLikeJson, long Line);

/// <summary>
/// JSON dizisi (<c>[ {...}, {...} ]</c>), NDJSON ya da art arda yazılmış (girintili) JSON nesnelerini
/// karakter bazında tarayıp üst düzey değerleri tek tek verir. 50 MB'lık tek satırlık dizi de
/// belleğe bütün alınmaz; yalnızca o anki eleman tutulur.
/// </summary>
internal sealed class JsonValueSplitter(TextReader reader)
{
    private enum Mode { Between, InValue, InGarbage }

    public IEnumerable<JsonChunk> Split()
    {
        var buf = new char[64 * 1024];
        var sb = new StringBuilder();
        var mode = Mode.Between;
        bool sawFirst = false, inArray = false, inString = false, escape = false;
        int depth = 0;
        long line = 1, valueLine = 1;

        int n;
        while ((n = reader.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c == '\n') line++;
                switch (mode)
                {
                    case Mode.Between:
                        if (char.IsWhiteSpace(c) || c == '\uFEFF') continue;
                        if (!sawFirst)
                        {
                            sawFirst = true;
                            if (c == '[')
                            {
                                inArray = true;
                                continue;
                            }
                        }
                        if (inArray && c == ',') continue;
                        if (inArray && c == ']')
                        {
                            inArray = false;
                            continue;
                        }
                        sb.Clear();
                        sb.Append(c);
                        valueLine = line;
                        if (c is '{' or '[')
                        {
                            mode = Mode.InValue;
                            depth = 1;
                            inString = false;
                            escape = false;
                        }
                        else
                        {
                            mode = Mode.InGarbage;
                        }
                        break;

                    case Mode.InValue:
                        sb.Append(c);
                        if (inString)
                        {
                            if (escape) escape = false;
                            else if (c == '\\') escape = true;
                            else if (c == '"') inString = false;
                        }
                        else if (c == '"') inString = true;
                        else if (c is '{' or '[') depth++;
                        else if (c is '}' or ']' && --depth == 0)
                        {
                            yield return new JsonChunk(sb.ToString(), true, valueLine);
                            mode = Mode.Between;
                        }
                        break;

                    case Mode.InGarbage:
                        if (c == '\n' || (inArray && c is ',' or ']'))
                        {
                            yield return new JsonChunk(sb.ToString().TrimEnd('\r'), false, valueLine);
                            mode = Mode.Between;
                            if (c == ']') inArray = false;
                        }
                        else sb.Append(c);
                        break;
                }
            }
        }

        if (mode == Mode.InValue) yield return new JsonChunk(sb.ToString(), true, valueLine);
        else if (mode == Mode.InGarbage && sb.Length > 0) yield return new JsonChunk(sb.ToString().TrimEnd('\r'), false, valueLine);
    }
}
