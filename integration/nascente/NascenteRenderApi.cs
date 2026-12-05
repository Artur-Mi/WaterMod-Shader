// Nascente render API, version 1: lets an external renderer (the Water Mod Shader client plugin) draw Nascente's water.
//
// Drop this file into Data/Scripts/Nascente/ next to Nascente.cs: it is another part of the partial class NascenteSession.
// Then make the four small edits listed in integration/nascente/README.md (EnviarApi and DesenharTudo).
//
// Contract (all calls on the game thread, from the plugin's Update, never during the mod's own update):
//   "RenderApiVersion"  Func<int>                  1 for this file.
//   "ChunkCells"        Func<int>                  cells per chunk side (Bloco.C, 32).
//   "GetSprings"        Action<List<(id, planetId, centre, origin, dir, cellSize)>>   every spring whose planet is known.
//   "GetChunks"         Action<springId, List<(bx, by, state, lakeLevel, lakeMask)>>   chunks with something to draw:
//                       state 1 = still lake (only lakeLevel and lakeMask: 4x4 groups of 8x8 cells, bit gi + gj * 4),
//                       state 2 = resting water read cell by cell, state 3 = moving water read cell by cell.
//   "CopyChunk"         Func<springId, bx, by, ground[], depth[], flags[], bool>   for states 2 and 3: copies ground height
//                       and water depth (metres; heights above the spring's radius R0) and per-cell flags
//                       (1 visible water, 2 the Water Mod's sea, 4 block cell, 8 ground read) into the caller's arrays
//                       (Bloco.T entries each). False if the chunk is gone or not read yet.
//   "SetExternalLayers" Action<int>                layers the renderer draws instead of the mod (ExternalSheets,
//                       ExternalUnderwater, ExternalCaves). Must be repeated at least every 2 s; if the renderer stops,
//                       the mod draws everything itself again after 2 s.
using System;
using System.Collections.Generic;
using VRage;
using VRageMath;

namespace NascenteMod
{
    public partial class NascenteSession
    {
        public const int RenderApiVersion = 1;

        // Layers an external renderer can take over (bit flags for "SetExternalLayers").
        public const int ExternalSheets = 1;      // the water surface: detailed cells, far quads, still-lake planes
        public const int ExternalUnderwater = 2;  // the underwater overlay (Mergulho)
        public const int ExternalCaves = 4;       // water planes in tunnels and caves

        int _externalLayers;
        int _externalTick = -100000;

        /// <summary>Layers an external renderer draws right now (0 if it has not confirmed them in the last 2 s).</summary>
        int ExternalLayersNow()
        {
            return _tick - _externalTick <= 120 ? _externalLayers : 0;
        }

        void AddRenderApi(Dictionary<string, Delegate> api)
        {
            api["RenderApiVersion"] = new Func<int>(RenderApiGetVersion);
            api["ChunkCells"] = new Func<int>(RenderApiChunkCells);
            api["GetSprings"] = new Action<List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>>>(RenderApiGetSprings);
            api["GetChunks"] = new Action<long, List<MyTuple<int, int, int, float, int>>>(RenderApiGetChunks);
            api["CopyChunk"] = new Func<long, int, int, float[], float[], byte[], bool>(RenderApiCopyChunk);
            api["SetExternalLayers"] = new Action<int>(RenderApiSetExternalLayers);
        }

        int RenderApiGetVersion()
        {
            return RenderApiVersion;
        }

        int RenderApiChunkCells()
        {
            return Bloco.C;
        }

        // (id, planet id, planet centre, origin, dir, cell size). The renderer derives the rest exactly as Nascente.Iniciar:
        // up = normalize(origin - centre), frente = cross(up, dir), R0 = |origin - centre|.
        void RenderApiGetSprings(List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>> list)
        {
            if (list == null)
                return;
            list.Clear();
            foreach (var s in _nasc.Values)
            {
                if (s.Planet == null)
                    continue;
                list.Add(new MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>(s.Id, s.PlanetId, s.Centro, s.Origem, s.Dir, s.Cs));
            }
        }

        // (bx, by, state, lake level, lake mask) for every chunk with something to draw; state as Estado(b).
        void RenderApiGetChunks(long springId, List<MyTuple<int, int, int, float, int>> list)
        {
            if (list == null)
                return;
            list.Clear();
            Nascente s;
            if (!_nasc.TryGetValue(springId, out s) || s.Planet == null)
                return;
            foreach (var b in s.Blocos.Values)
            {
                int e = Estado(b);
                if (e == 0 || (e == 1 && b.LagoMask == 0))
                    continue;
                list.Add(new MyTuple<int, int, int, float, int>(b.BX, b.BY, e, b.LagoNivel, b.LagoMask));
            }
        }

        bool RenderApiCopyChunk(long springId, int bx, int by, float[] ground, float[] depth, byte[] flags)
        {
            Nascente s;
            if (!_nasc.TryGetValue(springId, out s))
                return false;
            var b = s.Pegar(bx, by);
            if (b == null || !b.Pronto || ground == null || depth == null || flags == null
                || ground.Length < Bloco.T || depth.Length < Bloco.T || flags.Length < Bloco.T)
                return false;
            Array.Copy(b.G, ground, Bloco.T);
            Array.Copy(b.W, depth, Bloco.T);
            for (int k = 0; k < Bloco.T; k++)
            {
                int f = 0;
                if (AguaVisivel(b, k % Bloco.C, k / Bloco.C)) f |= 1;
                if (b.Mar[k]) f |= 2;
                if (b.Bl[k]) f |= 4;
                if (b.Amostrado[k]) f |= 8;
                flags[k] = (byte)f;
            }
            return true;
        }

        void RenderApiSetExternalLayers(int layers)
        {
            _externalLayers = layers;
            _externalTick = _tick;
        }
    }
}
