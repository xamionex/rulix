namespace Rulix
{
    /// <summary>
    /// Decides when the player hears that the rules went on or off.
    /// A state that is over again after a moment, like while a friend edits a rule, is not worth a message.
    /// </summary>
    public sealed class StatusNotice
    {
        public const string On = "Rules are on";
        private const double SettleSeconds = 1.0;

        private string _told = On;
        private string _next = On;
        private double _since;

        /// <summary>The player knows this already.</summary>
        public void Told(string status) { _told = _next = status; }

        /// <summary>The status to show now, or null when there is no news.</summary>
        public string Update(double now, string status, bool rightAway)
        {
            if (status != _next)
            {
                _next = status;
                _since = now;
            }
            if (status == _told || !rightAway && now - _since < SettleSeconds) return null;
            return _told = status;
        }
    }
}
