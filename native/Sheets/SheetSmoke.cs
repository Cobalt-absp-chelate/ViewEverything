#if DEBUG
using System;
using System.IO;
using System.Text;
using System.Threading;

namespace ViewEverything.Native;

internal static class SheetSmoke
{
    internal static void Run(string folder, Action<bool,string> check)
    {
        SheetData Read(string extension, string text)
        {
            string path = Path.Combine(folder, "table" + extension);
            File.WriteAllText(path, text);
            return SheetBook.Open(path, CancellationToken.None, true,extension.ToLowerInvariant()).Sheets[0];
        }

        var psv = Read(".PSV", "名称|编号\n\"山|海\"|0012\n");
        check(psv.Get(new(1, 0))?.Display == "山|海" && psv.Get(new(1, 1))?.Display == "0012", "quoted pipe columns");
        var grid = new SheetGrid();
        grid.Show(psv, default, 0, 0);
        grid.Measure(new System.Windows.Size(378, 144));
        grid.Arrange(new System.Windows.Rect(0, 0, 378, 144));
        grid.Scroll(.5, .75);
        check(grid.FromPoint(new(89, 39)) == new CellAddress(0, 0) &&
            grid.FromPoint(new(91, 41)) == new CellAddress(1, 1), "fractional spreadsheet hit test");
        grid.ScrollRequested = grid.Scroll;
        grid.Select(new CellAddress(4, 2));
        check(grid.FromPoint(new(59, 28)) == default &&
            grid.FromPoint(new(91, 41)) == new CellAddress(1, 1), "visible cell keeps fractional offset");
        grid.Select(new CellAddress(5, 3));
        check(grid.Active == new CellAddress(5, 3) && grid.FromPoint(new(377, 143)) == grid.Active,
            "keyboard reveal uses partial viewport");
        var tab = Read(".tab", "a\tb\n1\t2\n");
        check(tab.Get(new(1, 1))?.Display == "2", "tab columns");
        var lines = Read(".jsonl", "{\"a\":1,\"b\":\"风\"}\n{\"b\":\"海\",\"c\":[1,2]}\nnot json\n");
        check(lines.Get(new(2, 1))?.Display == "海" && lines.Get(new(2, 2))?.Display == "[1,2]" &&
            lines.Get(new(3, 3))?.Display == "not json", "JSONL sparse fields and raw lines");
        var single = Read(".ndjson", "\"单条消息\"");
        check(single.Get(new(1, 0))?.Display == "单条消息", "NDJSON scalar");
        string disguised = Path.Combine(folder, "table.png");
        const string disguisedData = "名称,代码\n\"北,南\",1024";
        File.WriteAllText(disguised, disguisedData);
        var detected = SheetFormats.DetectText(disguisedData);
        check(detected == ".csv" && SheetBook.Open(disguised, CancellationToken.None, true, detected)
            .Sheets[0].Get(new(1, 0))?.Display == "北,南", "table content overrides suffix");
        check(SheetFormats.DetectText("{\"a\":1}\n{\"a\":2}") == ".jsonl"
            && SheetFormats.DetectText("姓名\t年龄\n张三\t18") == ".tsv"
            && SheetFormats.DetectText("名称|代码\n海|01") == ".psv"
            && SheetFormats.DetectText("日期;高度(m)\n2026;10") == ".csv"
            && SheetFormats.DetectText("using System;\nusing System.IO;") == null
            && SheetFormats.DetectText("姓名|年龄\n---|---\n张三|18") == null
            && SheetFormats.DetectText("var a = f(1,2);\nvar b = f(3,4);") == null, "table text detection");
        var flat = Read(".fods", """
            <office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
            <office:spreadsheet><table:table table:name="统计"><table:table-row><table:table-cell office:value-type="string"><text:p>合计</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet></office:document>
            """);
        check(flat.Name == "统计" && flat.Get(default)?.Display == "合计", "flat ODF spreadsheet");

        string dbf = Path.Combine(folder, "table.dbf");
        using (var writer = new BinaryWriter(File.Create(dbf)))
        {
            var header = new byte[32];
            header[0] = 3; header[4] = 2; header[8] = 65; header[10] = 6; header[29] = 3;
            writer.Write(header);
            var field = new byte[32];
            Encoding.ASCII.GetBytes("NAME", field);
            field[11] = (byte)'C'; field[16] = 5;
            writer.Write(field);
            writer.Write((byte)13);
            writer.Write("*gone  Anna "u8);
        }
        var data = SheetBook.Open(dbf, CancellationToken.None).Sheets[0];
        check(data.RowCount == 2 && data.Get(new(1, 0))?.Display == "Anna", "DBF deleted records");
        var many = Read(".csv", new StringBuilder().Insert(0, "A,B\n", 10_100).ToString());
        check(many.Partial && many.RowCount == 10_000, "bounded spreadsheet preview");
        var book = SheetBook.Open(Path.Combine(folder, "table.csv"), CancellationToken.None);
        check(!book.Sheets[0].Partial && book.Sheets[0].RowCount == 10_100, "complete spreadsheet editor");
    }
}
#endif
