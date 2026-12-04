using SeaPower;

namespace AutoTOT
{
    /// <summary>
    /// The one way this mod turns a game object into a name for a log line or panel row. Never throws, and
    /// falls back to less informative names only when it must.
    /// </summary>
    internal static class UnitNaming
    {
        /// <summary>
        /// The object's UID and name; its Unity object name if the game's accessor throws (usually a destroyed
        /// object mid-frame); "?" if there is nothing.
        /// </summary>
        internal static string SafeName(ObjectBase o)
        {
            if (o == null) return "?";
            try { return o.getUIDAndName(); }
            catch
            {
                try { return o.name; } catch { return "?"; }
            }
        }
    }
}
