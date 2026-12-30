using ClientPlugin.Bridge;
using VRageMath;

namespace FluidBox
{
    static class TestBoat
    {
        /// <summary>The test boat: 20 x 7.5 x 5 m in 2.5 m blocks, the lowest block row ahead a slope (the prototype's boat). sub: cells per block.
        /// pointed: one more row ahead of slopes, as the boat of the game's scene bowwave has it.</summary>
        public static HullField Field(int sub = 4, bool pointed = false)
        {
            var whole = new[] { new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(-1, 1, -1), new Vector3(1, 1, -1),
                new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(-1, 1, 1), new Vector3(1, 1, 1) };
            var slope = new[] { whole[0], whole[2], whole[3], whole[4], whole[6], whole[7] };     // no corners below ahead
            byte[] full = HullField.CoverageOf(whole, sub), bow = HullField.CoverageOf(slope, sub);
            var blocks = new System.Collections.Generic.List<HullField.Block>();
            for (int x = 0; x < 8; x++)
            for (int y = 0; y < 2; y++)
            for (int z = 0; z < 3; z++)
                blocks.Add(new HullField.Block { Min = new Vector3I(x, y, z), Max = new Vector3I(x, y, z), Coverage = x == 7 && y == 0 ? bow : full });
            if (pointed)
            {
                // Without the corners ahead on the outer side; the middle one's lower block: without those ahead below
                byte[] left = HullField.CoverageOf(new[] { whole[0], whole[2], whole[4], whole[5], whole[6], whole[7] }, sub),
                    right = HullField.CoverageOf(new[] { whole[0], whole[1], whole[2], whole[3], whole[4], whole[6] }, sub);
                for (int i = 0; i < blocks.Count; i++)
                    blocks[i] = new HullField.Block { Min = blocks[i].Min, Max = blocks[i].Max, Coverage = full };
                for (int y = 0; y < 2; y++)
                for (int z = 0; z < 3; z++)
                    blocks.Add(new HullField.Block { Min = new Vector3I(8, y, z), Max = new Vector3I(8, y, z), Coverage = z == 0 ? left : z == 2 ? right : y == 0 ? bow : full });
            }
            return new HullField(blocks, 2.5f, sub, 1);
        }
    }
}
