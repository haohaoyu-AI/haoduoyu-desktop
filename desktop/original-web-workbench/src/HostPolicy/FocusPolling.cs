namespace Haoduoyu.OriginalUi.Policy;

public static class FocusPolling
{
    // The local clock, user actions and website change notifications run independently.
    public static int Seconds(bool known, bool local, bool remote, bool pending, bool visible)
        => !known || local || remote || pending ? 10 : visible ? 30 : 60;
}
