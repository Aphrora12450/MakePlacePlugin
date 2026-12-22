using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using MakePlacePlugin.Objects;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace MakePlacePlugin
{
    public static class Utils
    {
        public static string GetExteriorPartDescriptor(ExteriorPartsType partsType)
        {
            return partsType switch
            {
                ExteriorPartsType.Roof => "Roof",
                ExteriorPartsType.Walls => "Exterior Wall",
                ExteriorPartsType.Windows => "Window",
                ExteriorPartsType.Door => "Door",
                ExteriorPartsType.RoofOpt => "Roof Decor",
                ExteriorPartsType.WallOpt => "Exterior Wall Decor",
                ExteriorPartsType.SignOpt => "Placard",
                ExteriorPartsType.Fence => "Fence",
                _ => "Unknown"
            };
        }

        public static string GetInteriorPartDescriptor(InteriorPartsType partsType)
        {
            return partsType switch
            {
                InteriorPartsType.Walls => "Wall",
                InteriorPartsType.Windows => "Window",
                InteriorPartsType.Door => "Door",
                InteriorPartsType.Floor => "Floor",
                InteriorPartsType.Light => "Light",
                _ => "Unknown"
            };
        }

        public static string GetFloorDescriptor(InteriorFloor floor)
        {
            return floor switch
            {
                InteriorFloor.Ground => "Ground Floor",
                InteriorFloor.Basement => "Basement",
                InteriorFloor.Upstairs => "Upper Floor",
                InteriorFloor.External => "Main",
                _ => "Unknown"
            };
        }

        // The strings above are part of the MakePlace layout file format and must stay in English.
        // These helpers translate them for display in the plugin UI only.
        public static string LocalizeFixtureLevel(string level)
        {
            if (level == null) return string.Empty;
            if (level.StartsWith("Facility ")) return "设施 " + level.Substring("Facility ".Length);
            if (level.StartsWith("Landmark ")) return "地标 " + level.Substring("Landmark ".Length);
            return level switch
            {
                "Ground Floor" => "一楼",
                "Basement" => "地下室",
                "Upper Floor" => "二楼",
                "Main" => "主区域",
                "Unknown" => "未知",
                _ => level
            };
        }

        public static string LocalizeFixtureType(string type)
        {
            if (type == null) return string.Empty;
            return type switch
            {
                "Roof" => "屋顶",
                "Exterior Wall" => "外墙",
                "Windows" or "Window" => "窗户",
                "Door" => "门",
                "Roof Decor" => "屋顶装饰",
                "Exterior Wall Decor" => "外墙装饰",
                "Placard" => "招牌",
                "Fence" => "围栏",
                "Walls" or "Wall" => "墙壁",
                "Floor" => "地板",
                "Light" => "照明",
                "District" => "小区",
                "Grounds" => "地面",
                "Paths" => "道路",
                "Slopes" => "斜坡",
                "Facility" => "设施",
                "Landmark" => "地标",
                "Unknown" => "未知",
                _ => type
            };
        }

        public static string LocalizeFixtureName(string name)
        {
            if (name == null) return string.Empty;
            return name switch
            {
                "Mist" => "海雾村",
                "Lavender Beds" => "薰衣草苗圃",
                "Goblet" => "高脚孤丘",
                "Shirogane" => "白银乡",
                "Empyreum" => "穹顶皓天",
                "Minimalist" => "极简风格",
                "Dark Minimalist" => "暗色极简风格",
                "Overgrown" => "茂盛植被",
                "Dirt" => "泥土",
                "Stone" => "石材",
                "Tiled Brick" => "瓷砖",
                _ => name
            };
        }

        public static float DistanceFromPlayer(HousingGameObject obj, Vector3 playerPos)
        {
            return Distance(new Vector3(playerPos.X, playerPos.Y, playerPos.Z), new Vector3(obj.X, obj.Y, obj.Z));
        }

        public static double FastDistance(Vector3 v1, Vector3 v2) // for comparison, when actual distance doesn't matter
        {
            var x1 = Math.Pow(v2.X - v1.X, 2);
            var y1 = Math.Pow(v2.Y - v1.Y, 2);
            var z1 = Math.Pow(v2.Z - v1.Z, 2);

            return x1 + y1 + z1;
        }

        public static float Distance(Vector3 v1, Vector3 v2)
        {
            return (float)Math.Sqrt(FastDistance(v1, v2));
        }

        public static void StainButton(string id, Stain color, Vector2 size)
        {
            var floatColor = StainToVector4(color.Color);
            ImGui.ColorButton($"##{id}", floatColor, ImGuiColorEditFlags.NoTooltip, size);
        }

        public static Vector4 StainToVector4(uint stainColor)
        {
            var s = 1.0f / 255.0f;

            return new Vector4()
            {
                X = ((stainColor >> 16) & 0xFF) * s,
                Y = ((stainColor >> 8) & 0xFF) * s,
                Z = ((stainColor >> 0) & 0xFF) * s,
                W = ((stainColor >> 24) & 0xFF) * s
            };
        }

        public static HousingItem GetNearestHousingItem(IEnumerable<HousingItem> items, Vector3 position)
        {
            return items
                .OrderBy(item => FastDistance(position, new Vector3(item.X, item.Y, item.Z)))
                .FirstOrDefault();
        }
    }
}
