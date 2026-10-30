namespace Alpheon.Application;

// Educational fixtures only. No engine, persistence, credentials or provider calls.
public static class TrainingDemoData
{
    public static readonly DateTimeOffset Start = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset End = Start.AddDays(30);
    public static IReadOnlyList<DriftTrade> Backtest(decimal risk) => Create(risk, false, false);
    public static IReadOnlyList<DriftTrade> Paper(decimal risk, bool higherCosts) => Create(risk, true, higherCosts);
    public static DriftAnalysisReport Report(decimal risk = 1, bool higherCosts = false) =>
        DriftAnalysisCalculator.Compare(Backtest(risk), Paper(risk, higherCosts), Start, End, "TRY", 100000,
            "demo-config-v1", "demo-market-data", "demo-closed-position-ledger",
            ["Tamamı sentetik eğitim verisidir. Motor çalıştırılmadı, tarihsel veri indirilmedi veya gerçek emir oluşturulmadı.",
             "Aynı 30 günlük takvim ve örnek strateji sürümü; 18 backtest ve 15 paper pozisyonu karşılaştırılır.",
             "Paper örneğinde üç giriş gerçekleşmedi. Komisyon ve dolum farkı senaryo gereği oluşturuldu; gerçek neden tespiti değildir.",
             "Açık pozisyonlar ve gerçekleşmemiş PnL rapora eklenmez. Riskle ölçeklenen örnekler yatırım beklentisi değildir."]);

    private static IReadOnlyList<DriftTrade> Create(decimal risk, bool paper, bool stressed)
    {
        if (risk < .25m || risk > 2m) throw new ArgumentOutOfRangeException(nameof(risk));
        decimal[] gross = [460, 280, -190, 550, 330, -240, 610, 260, -310, 420, 370, -170, 520, 310, -220, 680, 390, -260];
        string[] symbols = ["BTCTRY", "ETHTRY", "SOLTRY"];
        var rows = new List<DriftTrade>();
        for (var i = 0; i < gross.Length; i++)
        {
            if (paper && i is 3 or 8 or 12) continue;
            var fee = (paper ? stressed ? 105m : 45m : 30m) * risk;
            var funding = (i % 4 == 0 ? -8m : 6m) * risk;
            var executionImpact = (paper ? stressed ? 85m : 20m : 0m) * risk;
            rows.Add(new($"{(paper ? "paper" : "backtest")}-{i + 1}", symbols[i % 3], Start.AddDays(i * 1.5).AddHours(paper ? 1 : 0),
                Start.AddDays(i * 1.5 + 1), gross[i] * risk - fee - funding - executionImpact, fee, funding));
        }
        return rows;
    }
}
