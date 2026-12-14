using System;
using System.Collections.Generic;
using System.Text;

namespace Digiplay;

// RFC-4180 CSV -> LocalizationTable (sutunlar: key,en,tr,de,...).
// Tirnakli cok satirli metin, "" escape, virgul ve HTML/RichText tam destekli; AOT-uyumlu.
public static class LocaleCsv
{
    public const string DefaultPath = "locales/strings.csv";

    public static LocalizationTable Parse(string csv)
    {
        var table = new LocalizationTable();
        if (string.IsNullOrEmpty(csv))
            return table;

        // UTF-8 BOM varsa atla
        int start = csv[0] == '\uFEFF' ? 1 : 0;
        var rows = ReadRows(csv, start);
        if (rows.Count == 0)
            return table;

        var header = rows[0];
        if (header.Count < 2)
            return table;

        // Sutun 0 = key, sutun 1..N = dil kodlari (sutun 1 = kaynak/varsayilan dil)
        table.Languages.Clear();
        var langs = new List<string>(header.Count - 1);
        for (int c = 1; c < header.Count; c++)
        {
            string lang = header[c].Trim().ToLowerInvariant();
            if (lang.Length > 0)
            {
                langs.Add(lang);
                table.Languages.Add(lang);
            }
        }
        if (langs.Count == 0)
            return table;

        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Count == 0) continue;
            string key = row[0].Trim();
            if (key.Length == 0 || key.StartsWith("#", StringComparison.Ordinal))
                continue;

            var vals = new List<string>(langs.Count);
            for (int c = 0; c < langs.Count; c++)
                vals.Add((c + 1 < row.Count) ? row[c + 1] : "");

            table.Entries.Add(new LocEntry { Key = key, Values = vals });
        }
        return table;
    }

    static List<List<string>> ReadRows(string s, int pos)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool inQuotes = false;
        int n = s.Length;

        for (int i = pos; i < n; i++)
        {
            char c = s[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < n && s[i + 1] == '"') { cell.Append('"'); i++; }
                    else inQuotes = false;
                }
                else
                {
                    if (c == '\r' && i + 1 < n && s[i + 1] == '\n') { cell.Append('\n'); i++; }
                    else cell.Append(c);
                }
            }
            else
            {
                if (c == '"' && cell.Length == 0)
                    inQuotes = true;
                else if (c == ',')
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < n && s[i + 1] == '\n') i++;
                    row.Add(cell.ToString());
                    cell.Clear();
                    if (row.Count > 1 || (row.Count == 1 && row[0].Length > 0))
                        rows.Add(row);
                    row = new List<string>();
                }
                else
                {
                    cell.Append(c);
                }
            }
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            if (row.Count > 1 || (row.Count == 1 && row[0].Length > 0))
                rows.Add(row);
        }
        return rows;
    }
}
