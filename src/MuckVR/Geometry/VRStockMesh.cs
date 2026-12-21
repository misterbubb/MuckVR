using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Reads geometry from verified stock meshes whose imported copies are CPU-unreadable.</summary>
    internal static class VRStockMesh
    {
        private readonly struct Layout
        {
            public readonly int RecordStart, RecordLength, IndexStart, StreamStart;
            public readonly int Stride;
            public readonly bool Inline;
            public readonly string Hash;
            public readonly string Asset;

            public Layout(int recordStart, int recordLength, int indexStart, int streamStart, string hash,
                int stride = VertexStride, bool inline = false, string asset = "sharedassets0.assets")
            {
                RecordStart = recordStart;
                RecordLength = recordLength;
                IndexStart = indexStart;
                StreamStart = streamStart;
                Hash = hash;
                Stride = stride;
                Inline = inline;
                Asset = asset;
            }
        }

        // Fingerprints for the stock Unity 2019.4.19f1 Windows Steam item meshes.
        // Tool tiers share meshes. Only record layouts and hashes are stored here.
        private static readonly Dictionary<(uint Indices, int Vertices), Layout> Layouts =
            new Dictionary<(uint, int), Layout>
        {
            { (2880, 1855), new Layout(5612032, 6188, 112, 129796756, "8FC890C3977888D4ADB07A0C7F2C4F7DAA9F8B798EB3E667BAD26DCF895E9ECB") }, // Houses
            { (450, 193), new Layout(4216296, 1328, 112, 81898780, "BC2333C059AF4899E9C2C31B96CCB09E1D8B275C980536A7234CD7F313AD025F", asset: "sharedassets1.assets") }, // Log
            { (3612, 2220), new Layout(4958912, 7648, 108, 128869156, "6253F3CFAFCE6E8ABFBB6C4B3BA80958E6ABE30F4B6E82195A399B60A28FA648") }, // Cart
            { (450, 197), new Layout(5179208, 1324, 108, 129355580, "BF9A976C88A7BC29B584C94DA78164BD5885FD368B159031A7474FDA549ADF37", stride: 24) }, // Tree
            { (414, 174), new Layout(5046200, 1252, 108, 129113844, "40B169B5D409E75799D69EE3638189BA36E1FC71331B7A13D745272F239304A4", stride: 24) }, // Oak and Dark Oak
            { (390, 169), new Layout(5106872, 1204, 108, 129226436, "1B6B901916D2BED229E98279F27CAD0908BBC16121967FD6A75B073176132E73", stride: 24) }, // Birch
            { (1068, 552), new Layout(4220072, 2564, 112, 81928252, "1AABA33E932B0C4CF81A2F6C18A09A620DE59839B7A23A40469696C17014B8F8", asset: "sharedassets1.assets") }, // Barrel
            { (348, 218), new Layout(5021856, 1120, 108, 129009988, "9D60918A24A8562F8F7AFB2D601D0292E4B173396F310C3F811544F90B9F8860", stride: 24) }, // Fir
            { (276, 202), new Layout(4443248, 980, 112, 81945916, "A642ED6978D246B38A88DE89E668C9A7449101CF763FDF4CF34DCD8A8104638B", asset: "sharedassets1.assets") }, // Ruby deposit
            { (1008, 728), new Layout(4217624, 2444, 112, 81904956, "92948524D2D628CAD892ADDAB648FE020EF6E5C619278C8CF346976095A3AC8F", asset: "sharedassets1.assets") }, // LogPile
            { (2700, 1740), new Layout(3185080, 5824, 108, 81840732, "144D729D745C5ACD16ED7A82F1511004A696188EB976595527E235FDD5BB266B", asset: "sharedassets1.assets") }, // RockPile
            { (60, 42), new Layout(5611480, 548, 112, 129795412, "D6E227FC266E3293B0EAA0508FD15F9FE4B851B9A1B868D266D439A1A59DF8A2") }, // Ruby
            { (66, 48), new Layout(5172240, 2832, 108, 308, "18CE9C3167F0A2967F23D2902945509A6E99BE09FA57A6FB9671EC530A8952CD", stride: 48, inline: true) }, // Coal
            { (66, 52), new Layout(5031000, 3024, 108, 308, "A9786BBD6C123790B3DF667BF5D291275DD3BC16CAD11E5299B04C923CB6E3FD", stride: 48, inline: true) }, // Flint
            { (108, 66), new Layout(4640408, 3788, 116, 400, "79C6C43A5D6FDE6E231C5FCAA84DB91DADCE1C61BDC2BF20D9634F62157B206B", stride: 48, inline: true) }, // Birch Wood
            { (132, 60), new Layout(5544056, 692, 112, 129643284, "31962BF2A59101C51072A978A15795C1D3B65A67197C2DCEDC889CFC4027C68B") }, // Rope
            { (138, 61), new Layout(5517824, 704, 112, 129617268, "099598B30C0A0A7C93EB71C1A9EA25D5526E501E829642DBD4338BC394A6D6AD") }, // Gulpon Shroom
            { (144, 34), new Layout(5166256, 712, 108, 129291132, "EE78D56866AFDAAD17789E76E5FBB0CF2E28897BD43E1AB2F15688A702844732") }, // Wolfskin
            { (150, 64), new Layout(5108080, 724, 108, 129230492, "592EDE15F7A161B7DC4759BDFE6685A3820B311EF3CF8604A6BC601385A5CA71") }, // Wheat
            { (180, 112), new Layout(5422336, 792, 116, 129526932, "B3E2F430A264952A18E868F18D3860230410C563BBC9D1502E37C5F0E73A7995") }, // Wood Roof
            { (180, 116), new Layout(5024672, 6324, 108, 536, "DFCE53D7B88E73313055A1C0A56BDCED8C75E989CB51D407F4A37C7BB7045F3A", stride: 48, inline: true) }, // Rock
            { (180, 120), new Layout(5423128, 792, 116, 129530516, "1106028E7E4118A1FA6E216A86B63D561D3DEAC375203EE3CEC9273E189B9CFA") }, // Wood Wall Tilted
            { (186, 126), new Layout(5168904, 796, 108, 129307772, "9D6E827170A4B5F00BF207161F6F49D69F5D35845822FEE627A287101053FCC4") }, // Adamantite Arrow
            { (240, 160), new Layout(4958008, 904, 108, 128864036, "E1B74DEF9D5C397ACEEDB46681E82BE7F276F766FD7486FC6EFEFA8E295623C4") }, // Hammer Shaft
            { (276, 160), new Layout(4657768, 984, 116, 128770020, "4C7F43AC95DAD76FCE401C38B4661A208F224A5636F71A1F796807513B0C120D") }, // Wood Doorway
            { (312, 196), new Layout(4644200, 1048, 108, 128754276, "8D5C07DD918AF719EE4D2EE0F0DC8CCBE79D32D0D71C384366A522147497A235") }, // Ancient Bone
            { (318, 204), new Layout(5576064, 1064, 112, 129745396, "C4F6B4DBE8D14C9906E96DEDDEA379D4A4CADFDA95181CDC1EAD305600FEF682") }, // Bark
            { (348, 110), new Layout(5550248, 1124, 112, 129678484, "217181E5E83F2D9608DD8D966EB92F252B4E62A4E5B0DA8F87F45DDA78E56B5D") }, // Bread
            { (348, 180), new Layout(5555336, 1124, 112, 129693172, "7AE4EA0D6D9B42282423822075EBD43D82DED5F95ED7FE56A5C97D88AB058DAB") }, // Torch
            { (372, 218), new Layout(5180536, 1168, 108, 129360308, "D53A1EF1502F324EED171CACF2270CED9CAB0D78437D5FDA51FF7661F0DF5332") }, // Fletching Table
            { (384, 159), new Layout(5410272, 1200, 116, 129487380, "D76D680015793519432708C872366B5C31E441EE5C218D8543F795CA8C95AE3E") }, // Red Apple
            { (390, 269), new Layout(5183424, 1204, 108, 129378996, "BBCB7775F0894FEA3E30B51B77A591742A1D04896B63642C9C2F0B77CE14E03F") }, // Wyvern Claws
            { (420, 96), new Layout(5509752, 1268, 112, 129582228, "0C4FEF5B0E7F745E1A2649EB69C7857E6A17D689B6DA1F6344FBF7A1E279407B") }, // Bowl
            { (423, 237), new Layout(5108808, 1272, 108, 129232540, "1F3A8B08EC992FA033C1C89DEEA353A7FE5A9C85557EC86C2A49DA4E287E1C58") }, // Wolf Claws
            { (432, 192), new Layout(4655680, 1296, 116, 128760548, "F2B7F812FF3F719AD664F2A940C4CF624E4DE1151B8539F220305702CDF8F881") }, // Wood Doorway
            { (438, 244), new Layout(4661240, 1300, 108, 128786916, "BE87C7FF3213BFD9538EF1CD9D5167350457BD43E0158789F8574074FFCC06EF") }, // Adamantite Pickaxe
            { (492, 128), new Layout(5541472, 1412, 112, 129634484, "2A6FE5DE28ECCB4157C2637EF7D092043391E460136ACA349A18DA4D30A7A881") }, // Dough
            { (510, 128), new Layout(5508304, 1448, 112, 129578132, "7174200882CD908079F19F5D51F767B04AF6D11453C98120E3855C1DF365A43E") }, // Meat Soup
            { (636, 332), new Layout(5022976, 1696, 108, 129015220, "F86C62E0007799C47438EAD5F07B08B795C4C351F9BB90BA2DFA86A4BA2F22EB") }, // Flax
            { (648, 366), new Layout(5181704, 1720, 108, 129367284, "CF5AFBD9F366396808CC1ABF0FD29DA7D631EB11097399FD91996D92B471AD2D") }, // Adamantite Sword
            { (684, 373), new Layout(5516024, 1796, 112, 129605332, "82240732549A375850D31F4B744BD9773A2CD3ACEA7D26AB21598ABC9C5EE74E") }, // Raw Meat
            { (708, 156), new Layout(5512320, 1844, 112, 129589780, "C9F09DB8CA60B45E57BEEACB2FA9FAF11C456E10FAF8BA2705C781A12D80FD4D") }, // Meat Pie
            { (720, 432), new Layout(4966560, 1864, 108, 128940196, "D67AFE5B013DB629DAFF9E3EABD162E63F4E89F6B704D15E01DA3CDCDFEC0CD0") }, // Chunky Hammer
            { (756, 486), new Layout(5166968, 1936, 108, 129292220, "2CC7E503EF41F728D70A6C7A9D9324FDC2124C752A76138534FE0A40A32139A3") }, // Wood Bow
            { (828, 456), new Layout(5177128, 2080, 108, 129340988, "6A9F1BEC07AABA36A427A76F1341FDB265D9E9CB2366726249E22C134E902556") }, // Shovel
            { (936, 590), new Layout(5227128, 2300, 112, 129437972, "0F9C20A7C7B703A40742A27670D0083E3AE6EFF229E8483CE72AC5AC075635FE") }, // Steel Boots
            { (990, 382), new Layout(5606664, 2408, 112, 129771316, "33C068D1CA1E4B7C42706C9C3CF01C02CA081169016CE7A350F9FFAD509D5771") }, // Wyvern Dagger
            { (1032, 400), new Layout(5184632, 2492, 112, 129387604, "9878B02B4E698E762C4D71A33D9F26AE1DD044DDBB285C16E239370CD5FC3B28") }, // Spear Tip
            { (1083, 477), new Layout(5518528, 2596, 112, 129619220, "9FA5F4B711C2F2A2BFDA94383F854BBD7B526875B1A135BAA690156E6EE49EA2") }, // Gronks Sword
            { (1296, 660), new Layout(5672480, 3020, 112, 129856116, "CC4EEED672ED652E50F3B866560A3C8E7A2F52DC28B74451A3E8EBAA131D9BCF") }, // Steel Helmet
            { (1332, 497), new Layout(4628872, 3092, 112, 128687172, "C679CBDE968F94D1A6FF10034A2B1407B9FC7575ABB01F8957A375308EC8999E") }, // Flax Fibers
            { (1374, 728), new Layout(5066064, 38272, 292, 3108, "FB5CCAF5E2CBFF4506F08561605E6460CAFF0C9146D116C204BA782C28A12149", stride: 40, inline: true) }, // Chest
            { (1404, 758), new Layout(5051928, 3232, 108, 129126788, "FB363BAB0F40B10ECE86F11FE3DBB9408F3F8B41964751AC32DC2C4E05120F10") }, // Adamantite Axe
            { (1464, 936), new Layout(5504944, 3356, 112, 129548180, "A785A64765D6967311F64A3C46D3AF7159F72600D5C9716BC70FC68E9F8260A3") }, // Steel Chestplate
            { (1725, 1069), new Layout(5765128, 3880, 112, 129877236, "1EA4A07152CD4FA820F630EE4F1947BC4407B31898DED53DBE238411129A26E8") }, // Steel Pants
            { (2016, 944), new Layout(5061608, 4456, 108, 129182948, "AC4BFCFD54E13BB74CFB01298AE4FC7ECE632D6C8E8E9CACD314230C2DC5959E") }, // Ancient Bow
            { (2532, 1040), new Layout(5544752, 5492, 112, 129645204, "B3E5DA5F8F9103180EA791B52D1B0FE698D860368F8F2430824CD494BA46BA8F") }, // Chiefs Spear
            { (3252, 1392), new Layout(4633472, 6936, 116, 128709732, "893F581788F462E25A70EF33913DC010C92605153CEC4B7B06EE3FFD50DD7EC0") }, // Night Blade
            { (3264, 1077), new Layout(5415384, 6952, 108, 129492468, "2AB8C83ECBC3191DBB590CB9A7A1C2C116DE6E2103B48A6A479CF5694D6E0D26") }, // Boat Map
        };

        // These planks and poles share both counts. Their authored dimensions distinguish them.
        private static readonly Dictionary<(uint Indices, int Vertices), (Vector3 Size, Layout Data)[]> SizedLayouts =
            new Dictionary<(uint, int), (Vector3, Layout)[]>
        {
            { (108, 70), new[]
                {
                    (new Vector3(0.095106f, 0.5f, 0.090451f), new Layout(5511024, 644, 112, 129585300, "C88791A90320D34CF73287C48037D38970C45E831336F0F99F2DB0A02BA72701")), // Wood Pole
                    (new Vector3(0.095106f, 1f, 0.090451f), new Layout(5511672, 644, 112, 129587540, "C3B8D5525B0B3CC46397FFCAC888578CD0149D3DC0E5A1E8CF1A7CD53F4DCF70")), // Wood Pole
                }
            },
            { (180, 104), new[]
                {
                    (new Vector3(1f, 0.5f, 0.1f), new Layout(4656976, 792, 116, 128766692, "918146FEE518A822BC0D7203D0F715DC5E3CDFD878F7330F83E7221116EF46CA")), // Wood Wall Half
                    (new Vector3(1f, 0.1f, 1f), new Layout(4658752, 792, 116, 128775140, "2D3265C813919ADA6BEA668CBEEBCC60DF9C73F53B094AE973757D50E2B78809")), // Wood Floor
                    (new Vector3(1f, 1f, 0.1f), new Layout(4659544, 792, 116, 128778468, "4F5C45DA027D93DBD83837E13687F3ED6759DD06120C3C703C922721E855EF1B")), // Wood Wall
                }
            },
            { (348, 216), new[]
                {
                    (new Vector3(1f, 0.55f, 1f), new Layout(5423920, 1132, 120, 129534356, "3F733A9BFEBE580100EFAC5A8D7E473206A8E0977BE4CF3B17BDAF8FB8ECD0F1")), // Wood stairs
                    (new Vector3(0.5f, 0.55f, 1f), new Layout(5425056, 1132, 120, 129541268, "9ABB2DC51E8973B6169160C32F3B1BB466A4E7AC051F5C09E4B84EFBB25BC2FC")), // Wood stairs thinn
                }
            },
        };

        internal const int VertexStride = 32;

        internal static bool IsRock(Mesh mesh) => mesh != null && mesh.name == "Cube" &&
            mesh.vertexCount == 116 && mesh.subMeshCount == 1 && mesh.GetIndexCount(0) == 180;

        internal static bool TryRead(Mesh source, string dataPath, out Vector3[] vertices, out int[] triangles) =>
            TryRead(source, dataPath, out vertices, out triangles, out _);

        internal static bool TryRead(Mesh source, string dataPath, out Vector3[] vertices, out int[] triangles,
            out byte[] vertexStream)
        {
            vertices = null;
            triangles = null;
            vertexStream = null;
            if (source.subMeshCount != 1)
                return false;
            uint indexCount = source.GetIndexCount(0);
            int vertexCount = source.vertexCount;
            if (!TryGetLayout(source, (indexCount, vertexCount), out Layout layout))
                return false;

            try
            {
                byte[] record = ReadRange(dataPath, layout.Asset, layout.RecordStart, layout.RecordLength);
                using (var sha = SHA256.Create())
                {
                    if (layout.Inline)
                    {
                        sha.ComputeHash(record);
                        vertexStream = new byte[vertexCount * layout.Stride];
                        Buffer.BlockCopy(record, layout.StreamStart, vertexStream, 0, vertexStream.Length);
                    }
                    else
                    {
                        vertexStream = ReadRange(dataPath, layout.Asset + ".resS", layout.StreamStart,
                            vertexCount * layout.Stride);
                        sha.TransformBlock(record, 0, record.Length, record, 0);
                        sha.TransformFinalBlock(vertexStream, 0, vertexStream.Length);
                    }
                    if (BitConverter.ToString(sha.Hash).Replace("-", "") != layout.Hash)
                    {
                        vertexStream = null;
                        return false;
                    }
                }

                vertices = new Vector3[vertexCount];
                for (int i = 0; i < vertices.Length; i++)
                {
                    int p = i * layout.Stride;
                    vertices[i] = new Vector3(BitConverter.ToSingle(vertexStream, p), BitConverter.ToSingle(vertexStream, p + 4),
                        BitConverter.ToSingle(vertexStream, p + 8));
                }

                triangles = new int[indexCount];
                for (int i = 0; i < triangles.Length; i++)
                    triangles[i] = BitConverter.ToUInt16(record, layout.IndexStart + i * 2);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool TryGetLayout(Mesh source, (uint Indices, int Vertices) key, out Layout layout)
        {
            if (Layouts.TryGetValue(key, out layout))
                return true;
            if (!SizedLayouts.TryGetValue(key, out var layouts))
                return false;

            Vector3 size = source.bounds.size;
            foreach (var candidate in layouts)
            {
                if (candidate.Size != size)
                    continue;
                layout = candidate.Data;
                return true;
            }
            return false;
        }

        private static byte[] ReadRange(string directory, string file, int offset, int count)
        {
            using (var stream = File.OpenRead(Path.Combine(directory, file)))
            using (var reader = new BinaryReader(stream))
            {
                stream.Position = offset;
                byte[] data = reader.ReadBytes(count);
                if (data.Length != count)
                    throw new EndOfStreamException();
                return data;
            }
        }
    }
}
