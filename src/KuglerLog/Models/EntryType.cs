namespace KuglerLog.Models;

[Flags]
public enum EntryType
{
    None       = 0,
    Controller = 1,
    Binary     = 2,
    App        = 4,
    Error      = 8
}
