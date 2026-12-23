using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using MakePlacePlugin.Objects;
using MakePlacePlugin.Util;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using static MakePlacePlugin.Memory;
using HousingFurniture = Lumina.Excel.Sheets.HousingFurniture;

namespace MakePlacePlugin
{

    public class MakePlacePlugin : IDalamudPlugin
    {
        private const string HousingPosApplyIpc = "HousingPos.MakePlace.ApplyPreset";

        public string Name => "MakePlace Plugin—Aurora";
        public PluginUi Gui { get; private set; }
        public Configuration Config { get; private set; }

        public static List<HousingItem> ItemsToPlace = new List<HousingItem>();

        // Function for selecting an item, usually used when clicking on one in game.        
        public delegate void SelectItemDelegate(IntPtr housingStruct, IntPtr item);
        private static HookWrapper<SelectItemDelegate> SelectItemHook;

        public static bool CurrentlyPlacingItems = false;

        public static bool OriginalPlaceAnywhere = false;

        public static bool ApplyChange = false;

        public static SaveLayoutManager LayoutManager;

        public static bool logHousingDetour = false;

        internal static Location PlotLocation = new Location();

        public Layout Layout = new Layout();
        public List<HousingItem> InteriorItemList = new List<HousingItem>();
        public List<HousingItem> ExteriorItemList = new List<HousingItem>();
        public List<HousingItem> UnusedItemList = new List<HousingItem>();

        private ICallGateProvider<string, string> _housingPosApplyProvider = null!;

        public void Dispose()
        {
            try
            {
                _housingPosApplyProvider?.UnregisterFunc();
            }
            catch (Exception e)
            {
                LogError($"注销 HousingPos IPC 接口时出错：{e.Message}");
            }

            HookManager.Dispose();

            DalamudApi.ClientState.TerritoryChanged -= TerritoryChanged;
            DalamudApi.CommandManager.RemoveHandler("/makeplace");
            Gui?.Dispose();

        }

        public MakePlacePlugin(IDalamudPluginInterface pi)
        {
            DalamudApi.Initialize(pi);

            Config = DalamudApi.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            Config.Save();

            Initialize();

            DalamudApi.CommandManager.AddHandler("/makeplace", new CommandInfo(CommandHandler)
            {
                HelpMessage = "打开 MakePlace 插件窗口。"
            });
            Gui = new PluginUi(this);
            DalamudApi.ClientState.TerritoryChanged += TerritoryChanged;


            HousingData.Init(this);
            Memory.Init();
            LayoutManager = new SaveLayoutManager(this, Config);

            _housingPosApplyProvider = pi.GetIpcProvider<string, string>(HousingPosApplyIpc);
            _housingPosApplyProvider.RegisterFunc(ApplyHousingPosPreset);

            DalamudApi.PluginLog.Info("MakePlace 插件 v3.7.3 已初始化");
        }

        /// <summary>
        /// IPC endpoint called by HousingPos. Imports a MakePlace-format layout built from a HousingPos
        /// preset, matches it against the furniture placed in the current house, and starts MakePlace's
        /// regular whole-layout placement loop.
        /// </summary>
        /// <returns>"OK" on success, otherwise a message starting with "ERROR: ".</returns>
        private string ApplyHousingPosPreset(string layoutJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(layoutJson))
                    return "ERROR: HousingPos 预设为空。";

                if (CurrentlyPlacingItems)
                    return "ERROR: MakePlace 正在摆放家具，请稍候。";

                if (!Memory.Instance.CanEditItem())
                    return "ERROR: 请先在自己房屋内进入旋转（Rotate）模式。";

                if (Memory.Instance.GetCurrentTerritory() != Memory.HousingArea.Indoors)
                    return "ERROR: HousingPos 预设目前只能应用于室内房屋。";

                SaveLayoutManager.ImportLayoutFromJson(layoutJson);

                var total = InteriorItemList.Count;
                MatchLayout();
                var matched = InteriorItemList.Count(item => item.ItemStruct != IntPtr.Zero);
                Log($"已从 HousingPos 导入 {total} 件家具（{matched} 件匹配到已摆放的家具）");

                Config.ResetRecord();

                try
                {
                    ApplyLayout();
                }
                catch
                {
                    CurrentlyPlacingItems = false;
                    throw;
                }

                return "OK";
            }
            catch (Exception e)
            {
                LogError($"应用 HousingPos 预设时出错：{e.Message}", e.StackTrace ?? "");
                return $"ERROR: {e.Message}";
            }
        }

        public void Initialize()
        {
            SelectItemHook = HookManager.Hook<SelectItemDelegate>("48 85 D2 0F 84 ?? ?? ?? ?? 53 41 56 48 83 EC ?? 48 89 6C 24", SelectItemDetour);

            PlaceItemHook = HookManager.Hook<PlaceItemDelegate>("48 89 5C 24 10 48 89 74  24 18 57 48 83 EC 20 4c 8B 41 18 33 FF 0F B6 F2", PlaceItemDetour);

            GetGameObjectHook = HookManager.Hook<GetObjectDelegate>("E8 ?? ?? ?? ?? EB ?? 48 3D", GetGameObject);

            GetObjectFromIndexHook = HookManager.Hook<GetActiveObjectDelegate>("E8 ?? ?? ?? ?? EB ?? 41 0F B7 D0", GetObjectFromIndex);

            GetYardIndexHook = HookManager.Hook<GetIndexDelegate>("E8 ?? ?? ?? ?? 44 0F B7 D8", GetYardIndex);

        }

        public delegate void PlaceItemDelegate(IntPtr housingStruct, IntPtr item);
        private static HookWrapper<PlaceItemDelegate> PlaceItemHook;
        unsafe static public void PlaceItemDetour(IntPtr housing, IntPtr item)
        {
            // Use the real item pointer; MakePlace now keeps a valid reference for the matched furniture.
            DalamudApi.PluginLog.Debug(string.Format("正在放置家具 {0}", (housing + 24).ToString()));
            PlaceItemHook.Original(housing, item);
        }
        unsafe static public void PlaceItem(IntPtr item)
        {
            PlaceItemDetour((IntPtr)Memory.Instance.HousingStructure, item);
        }


        internal delegate ushort GetIndexDelegate(byte plotNumber, ushort inventoryIndex);
        internal static HookWrapper<GetIndexDelegate> GetYardIndexHook;
        internal static ushort GetYardIndex(byte plotNumber, ushort inventoryIndex)
        {
            var result = GetYardIndexHook.Original(plotNumber, inventoryIndex);
            return result;
        }

        internal delegate IntPtr GetActiveObjectDelegate(IntPtr ObjList, uint index);

        internal static IntPtr GetObjectFromIndex(IntPtr ObjList, uint index)
        {
            var result = GetObjectFromIndexHook.Original(ObjList, index);
            return result;
        }

        internal delegate IntPtr GetObjectDelegate(IntPtr ObjList, ushort index);
        internal static HookWrapper<GetObjectDelegate> GetGameObjectHook;
        internal static HookWrapper<GetActiveObjectDelegate> GetObjectFromIndexHook;

        internal static IntPtr GetGameObject(IntPtr ObjList, ushort index)
        {
            return GetGameObjectHook.Original(ObjList, index);
        }

        unsafe static public void SelectItemDetour(IntPtr housing, IntPtr item)
        {
            SelectItemHook.Original(housing, item);
        }


        unsafe static public void SelectItem(IntPtr item)
        {
            SelectItemDetour((IntPtr)Memory.Instance.HousingStructure, item);
        }


        public unsafe void RecursivelyPlaceItems()
        {

            if (!Memory.Instance.CanEditItem() || ItemsToPlace.Count == 0)
            {
                Cleanup();
                return;
            }

            try
            {
                while (ItemsToPlace.Count > 0)
                {
                    var item = ItemsToPlace.First();
                    ItemsToPlace.RemoveAt(0);

                    if (item.ItemStruct == IntPtr.Zero) continue;

                    if (item.CorrectLocation && item.CorrectRotation)
                    {
                        Log($"{item.Name} 已经摆放正确");
                        continue;
                    }

                    SetItemPosition(item);

                    DalamudApi.Framework.RunOnTick(RecursivelyPlaceItems, TimeSpan.FromMilliseconds(Config.LoadInterval));
                    return;
                }

            }
            catch (Exception e)
            {
                LogError($"错误：{e.Message}", e.StackTrace);
            }

            Cleanup();

            void Cleanup()
            {
                Memory.Instance.SetPlaceAnywhere(OriginalPlaceAnywhere);
                CurrentlyPlacingItems = false;
                Log("布局应用完成");
            }
        }

        unsafe public static void SetItemPosition(HousingItem rowItem)
        {

            if (!Memory.Instance.CanEditItem())
            {
                LogError("只能在旋转模式下设置位置。");
                return;
            }

            if (rowItem.ItemStruct == IntPtr.Zero) return;

            Log("正在摆放：" + rowItem.Name);

            var MemInstance = Memory.Instance;

            logHousingDetour = true;
            ApplyChange = true;

            SelectItem(rowItem.ItemStruct);


            Vector3 position = new Vector3(rowItem.X, rowItem.Y, rowItem.Z);
            Vector3 rotation = new Vector3();

            rotation.Y = (float)(rowItem.Rotate * 180 / Math.PI);

            if (MemInstance.GetCurrentTerritory() == Memory.HousingArea.Outdoors)
            {
                var rotateVector = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -PlotLocation.rotation);
                position = Vector3.Transform(position, rotateVector) + PlotLocation.ToVector();
                rotation.Y = (float)((rowItem.Rotate - PlotLocation.rotation) * 180 / Math.PI);
            }
            MemInstance.WritePosition(position);
            MemInstance.WriteRotation(rotation);

            PlaceItem(rowItem.ItemStruct);

            rowItem.CorrectLocation = true;
            rowItem.CorrectRotation = true;

        }

        public void ApplyLayout()
        {
            if (CurrentlyPlacingItems)
            {
                Log("正在摆放中。");
                return;
            }

            CurrentlyPlacingItems = true;
            Log($"正在应用布局，摆放间隔 {Config.LoadInterval} 毫秒");

            ItemsToPlace.Clear();

            List<HousingItem> placedLast = new List<HousingItem>();

            List<HousingItem> toBePlaced;

            if (Memory.Instance.GetCurrentTerritory() == Memory.HousingArea.Indoors)
            {
                toBePlaced = new List<HousingItem>();
                foreach (var houseItem in InteriorItemList)
                {
                    if (IsSelectedFloor(houseItem.Y))
                    {
                        toBePlaced.Add(houseItem);
                    }
                }
            }
            else
            {
                toBePlaced = new List<HousingItem>(ExteriorItemList);
            }

            foreach (var item in toBePlaced)
            {
                if (item.IsTableOrWallMounted)
                {
                    placedLast.Add(item);
                }
                else
                {
                    ItemsToPlace.Add(item);
                }
            }

            ItemsToPlace.AddRange(placedLast);


            if (Memory.Instance.GetCurrentTerritory() == Memory.HousingArea.Outdoors)
            {
                GetPlotLocation();
            }

            OriginalPlaceAnywhere = Memory.Instance.GetPlaceAnywhere();
            Memory.Instance.SetPlaceAnywhere(true);

            RecursivelyPlaceItems();
        }

        public bool MatchItem(HousingItem item, uint itemKey)
        {
            if (item.ItemStruct != IntPtr.Zero) return false;       // this item is already matched. We can skip

            return item.ItemKey == itemKey && IsSelectedFloor(item.Y);
        }

        public unsafe bool MatchExactItem(HousingItem item, uint itemKey, HousingGameObject obj)
        {
            if (!MatchItem(item, itemKey)) return false;

            if (item.Stain != obj.color) return false;

            var matNumber = obj.Item->MaterialManager->MaterialSlot1;

            if (item.MaterialItemKey == 0 && matNumber == 0) return true;
            else if (item.MaterialItemKey != 0 && matNumber == 0) return false;

            var matItemKey = HousingData.Instance.GetMaterialItemKey(item.ItemKey, matNumber);
            if (matItemKey == 0) return true;

            return matItemKey == item.MaterialItemKey;

        }

        public unsafe void MatchLayout()
        {

            List<HousingGameObject> allObjects = null;
            Memory Mem = Memory.Instance;

            Quaternion rotateVector = new();
            var currentTerritory = Mem.GetCurrentTerritory();

            switch (currentTerritory)
            {
                case HousingArea.Indoors:
                    Mem.TryGetNameSortedHousingGameObjectList(out allObjects);
                    InteriorItemList.ForEach(item =>
                    {
                        item.ItemStruct = IntPtr.Zero;
                    });
                    break;

                case HousingArea.Outdoors:
                    GetPlotLocation();
                    allObjects = Mem.GetExteriorPlacedObjects();
                    ExteriorItemList.ForEach(item =>
                    {
                        item.ItemStruct = IntPtr.Zero;
                    });
                    rotateVector = Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlotLocation.rotation);
                    break;
                case HousingArea.Island:
                    Mem.TryGetIslandGameObjectList(out allObjects);
                    ExteriorItemList.ForEach(item =>
                    {
                        item.ItemStruct = IntPtr.Zero;
                    });
                    break;
            }

            List<HousingGameObject> unmatched = new List<HousingGameObject>();

            // first we find perfect match
            foreach (var gameObject in allObjects)
            {
                if (!IsSelectedFloor(gameObject.Y)) continue;

                uint furnitureKey = gameObject.housingRowId;
                HousingItem houseItem = null;

                Vector3 localPosition = new Vector3(gameObject.X, gameObject.Y, gameObject.Z);
                float localRotation = gameObject.rotation;

                if (currentTerritory == HousingArea.Indoors)
                {
                    var furniture = DalamudApi.DataManager.GetExcelSheet<HousingFurniture>().GetRow(furnitureKey);
                    var itemKey = furniture.Item.Value.RowId;
                    houseItem = Utils.GetNearestHousingItem(
                        InteriorItemList.Where(item => MatchExactItem(item, itemKey, gameObject)),
                        localPosition
                    );
                }
                else
                {
                    if (currentTerritory == HousingArea.Outdoors)
                    {
                        localPosition = Vector3.Transform(localPosition - PlotLocation.ToVector(), rotateVector);
                        localRotation += PlotLocation.rotation;
                    }

                    var furniture = DalamudApi.DataManager.GetExcelSheet<HousingYardObject>().GetRow(furnitureKey);
                    var itemKey = furniture.Item.Value.RowId;
                    houseItem = Utils.GetNearestHousingItem(
                        ExteriorItemList.Where(item => MatchExactItem(item, itemKey, gameObject)),
                        localPosition
                    );

                }

                if (houseItem == null)
                {
                    unmatched.Add(gameObject);
                    continue;
                }

                // check if it's already correctly placed & rotated
                var locationError = houseItem.GetLocation() - localPosition;
                houseItem.CorrectLocation = locationError.Length() < 0.00001;
                houseItem.CorrectRotation = localRotation - houseItem.Rotate < 0.001;

                houseItem.ItemStruct = (IntPtr)gameObject.Item;
            }

            UnusedItemList.Clear();

            // then we match even if the dye doesn't fit
            foreach (var gameObject in unmatched)
            {

                uint furnitureKey = gameObject.housingRowId;
                HousingItem houseItem = null;

                Item item;
                Vector3 localPosition = new Vector3(gameObject.X, gameObject.Y, gameObject.Z);
                float localRotation = gameObject.rotation;

                if (currentTerritory == HousingArea.Indoors)
                {
                    var furniture = DalamudApi.DataManager.GetExcelSheet<HousingFurniture>().GetRow(furnitureKey);
                    item = furniture.Item.Value;
                    houseItem = Utils.GetNearestHousingItem(
                        InteriorItemList.Where(hItem => MatchItem(hItem, item.RowId)),
                        new Vector3(gameObject.X, gameObject.Y, gameObject.Z)
                    );
                }
                else
                {
                    if (currentTerritory == HousingArea.Outdoors)
                    {
                        localPosition = Vector3.Transform(localPosition - PlotLocation.ToVector(), rotateVector);
                        localRotation += PlotLocation.rotation;
                    }
                    var furniture = DalamudApi.DataManager.GetExcelSheet<HousingYardObject>().GetRow(furnitureKey);
                    item = furniture.Item.Value;
                    houseItem = Utils.GetNearestHousingItem(
                        ExteriorItemList.Where(hItem => MatchItem(hItem, item.RowId)),
                        localPosition
                    );
                }
                if (houseItem == null)
                {
                    var unmatchedItem = new HousingItem(
                    item,
                    gameObject.color,
                    gameObject.X,
                    gameObject.Y,
                    gameObject.Z,
                    gameObject.rotation);
                    UnusedItemList.Add(unmatchedItem);
                    continue;
                }

                // check if it's already correctly placed & rotated
                var locationError = houseItem.GetLocation() - localPosition;
                houseItem.CorrectLocation = locationError.LengthSquared() < 0.0001;
                houseItem.CorrectRotation = localRotation - houseItem.Rotate < 0.001;

                houseItem.DyeMatch = false;

                houseItem.ItemStruct = (IntPtr)gameObject.Item;

            }

        }

        public unsafe void GetPlotLocation()
        {
            var mgr = Memory.Instance.HousingModule->outdoorTerritory;
            var territoryId = Memory.Instance.GetTerritoryTypeId();

            if (!DalamudApi.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var row))
            {
                LogError($"无法识别当前区域：{territoryId}");
                return;
            }

            var placeName = row.Name.ToString();
            byte currentPlot = (byte)(mgr->Plot + 1);

            // An overflow back to 0 means we're not actually inside a plot.
            if (currentPlot == 0)
            {
                LogError("当前不在任何地块中！");
                return;
            }

            PlotLocation = Plots.Map[placeName][currentPlot];
        }


        public unsafe void LoadExterior()
        {

            SaveLayoutManager.LoadExteriorFixtures();

            ExteriorItemList.Clear();

            var mgr = Memory.Instance.HousingModule->outdoorTerritory;

            var objectListAddr = (IntPtr)(&mgr->ObjectList);
            var activeObjList = (IntPtr)(mgr->Objects) - 0x08;

            GetPlotLocation();

            var rotateVector = Quaternion.CreateFromAxisAngle(Vector3.UnitY, PlotLocation.rotation);

            switch (PlotLocation.size)
            {
                case "s":
                    Layout.houseSize = "Small";
                    break;
                case "m":
                    Layout.houseSize = "Medium";
                    break;
                case "l":
                    Layout.houseSize = "Large";
                    break;

            }

            Layout.exteriorScale = 1;
            Layout.properties["entranceLayout"] = PlotLocation.entranceLayout;

            // Current clients can split exterior furnishings across two containers.
            var exteriorItemInventories = new[]
            {
                (InventoryType.HousingExteriorPlacedItems, 0),
                (InventoryType.HousingExteriorPlacedItems2, 40)
            };

            foreach (var (exteriorItemInventory, offset) in exteriorItemInventories)
            {
                var exteriorItemContainer = Memory.GetContainer(exteriorItemInventory);

                for (int i = 0; i < exteriorItemContainer->Size; i++)
                {
                    var item = exteriorItemContainer->GetInventorySlot(i);
                    if (item == null || item->ItemId == 0) continue;

                    if (!DalamudApi.DataManager.GetExcelSheet<Item>().TryGetRow(item->ItemId, out var itemRow)) continue;

                    var itemInfoIndex = GetYardIndex(mgr->Plot, (byte)(i + offset));

                    var itemInfo = HousingObjectManager.GetItemInfo(mgr, itemInfoIndex);
                    if (itemInfo == null)
                    {
                        continue;
                    }

                    var location = new Vector3(itemInfo->Position.X, itemInfo->Position.Y, itemInfo->Position.Z);

                    var newLocation = Vector3.Transform(location - PlotLocation.ToVector(), rotateVector);

                    var housingItem = new HousingItem(
                        itemRow,
                        item->Stains[0],
                        newLocation.X,
                        newLocation.Y,
                        newLocation.Z,
                        itemInfo->Rotation + PlotLocation.rotation
                    );

                    var gameObj = (HousingGameObject*)GetObjectFromIndex(activeObjList, (uint)itemInfo->Index);

                    if (gameObj == null)
                    {
                        gameObj = (HousingGameObject*)GetGameObject(objectListAddr, itemInfoIndex);

                        if (gameObj != null)
                        {

                            location = new Vector3(gameObj->X, gameObj->Y, gameObj->Z);

                            newLocation = Vector3.Transform(location - PlotLocation.ToVector(), rotateVector);

                            housingItem.X = newLocation.X;
                            housingItem.Y = newLocation.Y;
                            housingItem.Z = newLocation.Z;
                        }
                    }

                    if (gameObj != null)
                    {
                        housingItem.ItemStruct = (IntPtr)gameObj->Item;
                    }

                    ExteriorItemList.Add(housingItem);
                }
            }

            Config.Save();
        }

        public bool IsSelectedFloor(float y)
        {
            if (Memory.Instance.GetCurrentTerritory() != Memory.HousingArea.Indoors) return true;

            var houseSize = Memory.Instance.GetIndoorHouseSize();
            if (string.IsNullOrEmpty(houseSize) || string.Equals(houseSize, "Apartment", StringComparison.Ordinal)) return true;

            if (y < -0.001) return Config.Basement;
            if (y >= -0.001 && y < 6.999) return Config.GroundFloor;

            if (y >= 6.999)
            {
                if (Memory.Instance.HasUpperFloor()) return Config.UpperFloor;
                else return Config.GroundFloor;
            }

            return false;
        }


        public unsafe void LoadInterior()
        {
            SaveLayoutManager.LoadInteriorFixtures();

            List<HousingGameObject> dObjects;
            Memory.Instance.TryGetNameSortedHousingGameObjectList(out dObjects);

            InteriorItemList.Clear();

            foreach (var gameObject in dObjects)
            {
                uint furnitureKey = gameObject.housingRowId;

                if (!DalamudApi.DataManager.GetExcelSheet<HousingFurniture>().TryGetRow(furnitureKey, out var furniture)) continue;

                if (!furniture.Item.IsValid) continue;

                Item item = furniture.Item.Value;

                if (item.RowId == 0) continue;

                if (!IsSelectedFloor(gameObject.Y)) continue;

                var housingItem = new HousingItem(item, gameObject);
                housingItem.ItemStruct = (IntPtr)gameObject.Item;

                if (gameObject.Item != null && gameObject.Item->MaterialManager != null)
                {
                    ushort material = gameObject.Item->MaterialManager->MaterialSlot1;
                    housingItem.MaterialItemKey = HousingData.Instance.GetMaterialItemKey(item.RowId, material);
                }

                InteriorItemList.Add(housingItem);
            }

            Config.Save();

        }


        public unsafe void LoadIsland()
        {
            SaveLayoutManager.LoadIslandFixtures();

            List<HousingGameObject> objects;
            Memory.Instance.TryGetIslandGameObjectList(out objects);
            ExteriorItemList.Clear();

            foreach (var gameObject in objects)
            {
                uint furnitureKey = gameObject.housingRowId;

                if (!DalamudApi.DataManager.GetExcelSheet<HousingFurniture>().TryGetRow(furnitureKey, out var furniture)) continue;
                if (!furniture.Item.IsValid) continue;

                Item item = furniture.Item.Value;

                if (item.RowId == 0) continue;

                var housingItem = new HousingItem(item, gameObject);
                housingItem.ItemStruct = (IntPtr)gameObject.Item;

                ExteriorItemList.Add(housingItem);
            }

            Config.Save();
        }

        public void GetGameLayout()
        {

            Memory Mem = Memory.Instance;
            var currentTerritory = Mem.GetCurrentTerritory();

            var itemList = currentTerritory == HousingArea.Indoors ? InteriorItemList : ExteriorItemList;
            itemList.Clear();

            switch (currentTerritory)
            {
                case HousingArea.Outdoors:
                    LoadExterior();
                    break;

                case HousingArea.Indoors:
                    LoadInterior();
                    break;

                case HousingArea.Island:
                    LoadIsland();
                    break;
            }

            Log(String.Format("已载入 {0} 件家具", itemList.Count));

            Config.HiddenScreenItemHistory = new List<int>();
            Config.Save();
        }


        private void TerritoryChanged(uint e)
        {
            Config.DrawScreen = false;
            Config.Save();
        }

        public unsafe void CommandHandler(string command, string arguments)
        {
            var args = arguments.Trim().Replace("\"", string.Empty);

            try
            {
                if (string.IsNullOrEmpty(args) || args.Equals("config", StringComparison.OrdinalIgnoreCase))
                {
                    Gui.ConfigWindow.Visible = !Gui.ConfigWindow.Visible;
                }
            }
            catch (Exception e)
            {
                LogError(e.Message, e.StackTrace);
            }
        }

        public static void Log(string message, string detail_message = "")
        {
            var msg = $"{message}";
            DalamudApi.PluginLog.Info(detail_message == "" ? msg : detail_message);
            DalamudApi.ChatGui.Print(msg);
        }
        public static void LogError(string message, string detail_message = "")
        {
            var msg = $"{message}";
            DalamudApi.PluginLog.Error(msg);

            if (detail_message.Length > 0) DalamudApi.PluginLog.Error(detail_message);

            DalamudApi.ChatGui.PrintError(msg);
        }

    }

}
