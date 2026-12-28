using Verse;

namespace Multiplayer.Client;

internal sealed class ChangeNameWindow : AbstractTextInputWindow
{
    internal ChangeNameWindow()
    {
        title = "MpVersusYourName".Translate();
        curText = Multiplayer.username;
        acceptBtnLabel = "MpVersusChangeName".Translate();
        closeBtnLabel = "CancelButton".Translate();
    }

    public override bool Accept()
    {
        if (!PlayerNameField.Check(curText)) return false;
        if (curText != Multiplayer.username && Comms.SendChat("/name " + curText) != null) return false;
        Close();
        return true;
    }
}
