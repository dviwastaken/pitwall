using PitWall.Services;

namespace PitWall.Views;

/// <summary>MainWindow her sekmenin görünümüne ortak servisleri bir kez verir. Görünüm hub olaylarına kendisi abone olur.</summary>
public interface IPitWallView
{
    void Attach(AppServices services);
}
