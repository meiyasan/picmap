namespace RootView.Physics
{
    /// <summary>
    /// Nuclei by their PDG code, 10LZZZAAAI (L strange quarks, Z protons, A nucleons, I the level of
    /// excitation): what ROOT's particle table does not list, and Geant4 makes by the hundred in a
    /// shower (fragments, recoils). Named as Geant4 names them — deuteron, triton, He3, alpha, else
    /// the element and its mass number (O16, Rb84), with a star when excited. The elements are the
    /// periodic table's, which no version of anything changes.
    /// </summary>
    public static class NuclearCode
    {
        private static readonly string[] Elements =
        {
            "n", "H", "He", "Li", "Be", "B", "C", "N", "O", "F", "Ne", "Na", "Mg", "Al", "Si", "P", "S", "Cl", "Ar", "K", "Ca",
            "Sc", "Ti", "V", "Cr", "Mn", "Fe", "Co", "Ni", "Cu", "Zn", "Ga", "Ge", "As", "Se", "Br", "Kr", "Rb", "Sr", "Y", "Zr",
            "Nb", "Mo", "Tc", "Ru", "Rh", "Pd", "Ag", "Cd", "In", "Sn", "Sb", "Te", "I", "Xe", "Cs", "Ba", "La", "Ce", "Pr", "Nd",
            "Pm", "Sm", "Eu", "Gd", "Tb", "Dy", "Ho", "Er", "Tm", "Yb", "Lu", "Hf", "Ta", "W", "Re", "Os", "Ir", "Pt", "Au", "Hg",
            "Tl", "Pb", "Bi", "Po", "At", "Rn", "Fr", "Ra", "Ac", "Th", "Pa", "U", "Np", "Pu", "Am", "Cm", "Bk", "Cf", "Es", "Fm",
            "Md", "No", "Lr", "Rf", "Db", "Sg", "Bh", "Hs", "Mt", "Ds", "Rg", "Cn", "Nh", "Fl", "Mc", "Lv", "Ts", "Og",
        };

        /// <summary>True if the code is a nucleus' (ten digits, starting 100).</summary>
        public static bool IsNucleus(int pdg)
        {
            long code = System.Math.Abs((long)pdg);
            return code >= 1000000000L && code < 1100000000L;
        }

        /// <summary>Protons, nucleons and level of a nucleus' code; false if it is not one.</summary>
        public static bool Split(int pdg, out int z, out int a, out int level)
        {
            long code = System.Math.Abs((long)pdg);
            z = (int)(code / 10000 % 1000);
            a = (int)(code / 10 % 1000);
            level = (int)(code % 10);
            return IsNucleus(pdg) && z > 0 && a >= z;
        }

        /// <summary>The nucleus' name (anti- for a negative code); null if the code is not a nucleus'.</summary>
        public static string Name(int pdg)
        {
            if (!Split(pdg, out int z, out int a, out int level)) return null;
            string name;
            if (z == 1 && a == 2) name = "deuteron";
            else if (z == 1 && a == 3) name = "triton";
            else if (z == 2 && a == 3) name = "He3";
            else if (z == 2 && a == 4) name = "alpha";
            else name = (z < Elements.Length ? Elements[z] : "Z" + z) + a;
            if (level > 0) name += "*";
            return pdg < 0 ? "anti_" + name : name;
        }

        /// <summary>Its charge in units of e (the protons; minus for the antinucleus).</summary>
        public static double Charge(int pdg) => Split(pdg, out int z, out _, out _) ? (pdg < 0 ? -z : z) : 0;

        /// <summary>Its mass, roughly: A atomic mass units, GeV (binding left out; for display, not physics).</summary>
        public static double MassGeV(int pdg) => Split(pdg, out _, out int a, out _) ? a * 0.93149410242 : 0;
    }
}
