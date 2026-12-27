using Harbor.Ui.Framework.State;
using Harbor.Abstractions.Models;

namespace Harbor.Ui.App.Projection;

public interface IUiProjector
{
    UiScreenModel Project(UiState state, long revision = 0);
}