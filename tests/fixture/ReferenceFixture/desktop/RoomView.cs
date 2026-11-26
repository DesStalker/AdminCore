using AdminCore.Desktop.Contracts;
using Avalonia.Controls;

namespace ReferenceFixture.Desktop;

public sealed class RoomView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new TextBlock { Text = "Тестовий довідник приміщень для вибору через @." };
}
