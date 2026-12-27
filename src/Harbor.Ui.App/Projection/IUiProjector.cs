using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Projection;

public interface IUiProjector
{
    UiScreenModel Project(HarborUiState state, long revision = 0);
}