namespace PitWall.Services.Demo;

/// <summary>Demo rakip aracı: ideal profilin kendi temposuna ölçeklenmiş hali.</summary>
internal sealed class DemoAiCar
{
    public int Idx;
    public string Number = "", Name = "", ClassName = "", Team = "", License = "", CarName = "";
    public int ClassColor, ClassId, IRating, LicenseColor;
    public double ClassEst, BasePace;
    public int Grid;

    public double Dist, V, K, LapTimer, Last, Best;
    public int LapIdx, BestLap, Incidents, PitLap, FinishOrder;
    public bool Finished;
    public DemoPit Pit;
    public int Side;          // 2 sol, 3 sağ (oyuncu yanında)
    public bool InRange;

    public double Progress => Dist;
    public bool OnPitRoad => Pit.OnRoad;
}
