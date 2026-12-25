using System.Text; // expect: IDE0005

namespace RuleSamples // expect: IDE0161
{
    /// <summary>CG-20: formatting and naming.</summary>
    public class Style
    {
        private int notUnderscored = 1; // expect: IDE1006, IDE0044
        int _implicit; // expect: IDE0040

        public int Read(bool on)
        {
            if (on) return notUnderscored; // expect: IDE0011
            _implicit =  2; // expect: IDE0055
            return _implicit;
        }
    }

    public interface Unprefixed; // expect: IDE1006
}
