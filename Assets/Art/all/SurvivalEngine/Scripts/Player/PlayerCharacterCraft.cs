using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace SurvivalEngine
{
    /// <summary>
    /// Class that manages the player character crafting and building
    /// </summary>
    
    // 将制作意图与建筑预览拆开，由权威端决定实际消耗。
    [RequireComponent(typeof(PlayerCharacter))]
    public class PlayerCharacterCraft : MonoBehaviour
    {
        public float build_range = 0f;
        public GroupData[] craft_groups;

        public UnityAction<CraftData> onCraft;
        public UnityAction<Buildable> onBuild;

        private PlayerCharacter character;

        private Buildable current_buildable = null;
        private CraftData current_build_data = null;
        private CraftData current_crafting = null;
        private GameObject craft_progress = null;
        private float build_timer = 0f;
        private float craft_timer = 0f;
        private bool clicked_build = false;
        private InventorySlot build_pay_slot;

        private void Awake()
        {
            character = GetComponent<PlayerCharacter>();
        }

        void Start()
        {
            if (PlayerUI.Get(character.player_id))
            {
                PlayerUI.Get(character.player_id).onCancelSelection += CancelBuilding;
            }
        }

        // 只有拥有者读取取消和暂停输入，远端副本不抢占按键。
        void Update()
        {
            if (TheGame.Get().IsPaused())
                return;

            if (character.IsDead())
                return;

             build_timer += Time.deltaTime;
             craft_timer += Time.deltaTime;

            var networkPlayer = character.GetComponent<Haven.Gameplay.NetworkSurvivalPlayerAdapter>(); // 联机角色
            PlayerControls controls = networkPlayer && !networkPlayer.IsLocalOwner
                ? null : PlayerControls.Get(networkPlayer ? 0 : character.player_id);

            //Cancel building
            if (controls && (controls.IsPressUICancel() || controls.IsPressPause()))
                CancelBuilding();

            //Cancel crafting
            if (current_crafting != null && character.IsMoving())
                CancelCrafting();

            //Complete crafting after timer
            if (current_crafting != null)
            {
                if (craft_timer > current_crafting.craft_duration)
                    CompleteCrafting();
            }
        }

        //---- Crafting ----

        public bool CanCraft(CraftData item, bool skip_cost = false, bool skip_near = false)
        {
            if (item == null || character.IsDead())
                return false;

            bool has_craft_cost = skip_cost || HasCraftCost(item);
            bool has_near = skip_near || HasCraftNear(item);
            return has_near && has_craft_cost;
        }

        public bool CanCraft(CraftData item, InventorySlot pay_slot, bool skip_near = false)
        {
            if (item == null || character.IsDead())
                return false;

            bool has_craft_cost = HasCraftCost(item);
            bool has_pay_slot = HasCraftPaySlot(item, pay_slot);
            bool has_near = skip_near || HasCraftNear(item);
            bool has_cost = has_craft_cost || has_pay_slot;
            return has_near && has_cost;
        }

        public bool HasCraftPaySlot(CraftData item, InventorySlot pay_slot)
        {
            if (pay_slot != null)
            {
                ItemData idata = pay_slot.GetItem();
                return idata != null && idata.GetBuildData() == item;
            }
            return false;
        }

        public bool HasCraftCost(CraftData item)
        {
            bool can_craft = true;
            CraftCostData cost = item.GetCraftCost();
            Dictionary<GroupData, int> item_groups = new Dictionary<GroupData, int>(); //Add to groups so that fillers are not same than items

            foreach (KeyValuePair<ItemData, int> pair in cost.craft_items)
            {
                AddCraftCostItemsGroups(item_groups, pair.Key, pair.Value);
                if (!character.Inventory.HasItem(pair.Key, pair.Value))
                    can_craft = false; //Dont have required items
            }

            foreach (KeyValuePair<GroupData, int> pair in cost.craft_fillers)
            {
                int value = pair.Value + CountCraftCostGroup(item_groups, pair.Key);
                if (!character.Inventory.HasItemInGroup(pair.Key, value))
                    can_craft = false; //Dont have required items
            }

            foreach (KeyValuePair<CraftData, int> pair in cost.craft_requirements)
            {
                if (CountRequirements(pair.Key) < pair.Value)
                    can_craft = false; //Dont have required constructions
            }
            return can_craft;
        }

        public bool HasCraftNear(CraftData item)
        {
            bool can_craft = true;
            CraftCostData cost = item.GetCraftCost();
            if (cost.craft_near != null && !character.IsNearGroup(cost.craft_near) && !character.EquipData.HasItemInGroup(cost.craft_near))
                can_craft = false; //Not near required construction
            return can_craft;
        }

        private void AddCraftCostItemsGroups(Dictionary<GroupData, int> item_groups, ItemData item, int quantity)
        {
            foreach (GroupData group in item.groups) {
                if (item_groups.ContainsKey(group))
                    item_groups[group] += quantity;
                else
                    item_groups[group] = quantity;
            }
        }

        private int CountCraftCostGroup(Dictionary<GroupData, int> item_groups, GroupData group)
        {
            if (item_groups.ContainsKey(group))
                return item_groups[group];
            return 0;
        }

        public void PayCraftingCost(CraftData item)
        {
            CraftCostData cost = item.GetCraftCost();
            foreach (KeyValuePair<ItemData, int> pair in cost.craft_items)
            {
                character.Inventory.UseItem(pair.Key, pair.Value);
            }
            foreach (KeyValuePair<GroupData, int> pair in cost.craft_fillers)
            {
                character.Inventory.UseItemInGroup(pair.Key, pair.Value);
            }
        }

        public void PayCraftingCost(CraftData item, InventorySlot pay_slot)
        {
            if (pay_slot != null && pay_slot.inventory != null)
            {
                InventoryData inventory = pay_slot.inventory;
                inventory.RemoveItemAt(pay_slot.slot, 1);
            }
            else
            {
                PayCraftingCost(item);
            }
        }

        public int CountRequirements(CraftData requirement)
        {
            if (requirement is ItemData)
                return character.Inventory.CountItem((ItemData)requirement);
            else
                return SObject.CountSceneObjects(requirement);
        }

        //----- Craftin process -----

        // 普通配方直接提交制作命令，需要空间落点的配方进入放置流程。
        // data 为制作配方。
        public void StartCraftingOrBuilding(CraftData data)
        {
            if (data != null && data.GetConstruction() == null && data.GetPlant() == null && data.GetCharacter() == null)
            {
                Haven.Framework.Services.SurvivalCommand command = Haven.Framework.Services.SurvivalCommand.Create(
                    Haven.Framework.Services.SurvivalCommandType.Craft);
                command.DataId = data.id;
                if (Haven.Gameplay.SurvivalCommandRouting.TrySubmit(character, command))
                    return;
            }

            if (CanCraft(data))
            {
                ConstructionData construct = data.GetConstruction();
                PlantData plant = data.GetPlant();

                if (construct != null)
                    CraftConstructionBuildMode(construct);
                else if (plant != null)
                    CraftPlantBuildMode(plant, 0);
                else
                    StartCrafting(data);

                TheAudio.Get().PlaySFX("craft", data.craft_sound);
            }
        }

        //Start crafting with timer
        public void StartCrafting(CraftData data)
        {
            if (data != null && current_crafting == null)
            {
                current_crafting = data;
                craft_timer = 0f;
                character.StopMove();

                if (AssetData.Get().action_progress != null && data.craft_duration > 0.1f)
                {
                    craft_progress = Instantiate(AssetData.Get().action_progress, transform);
                    craft_progress.GetComponent<ActionProgress>().duration = data.craft_duration;
                }

                if (data.craft_duration < 0.01f)
                    CompleteCrafting();
            }
        }

        //After reached build position, start crafting duration / anim
        public void StartCraftBuilding()
        {
            if (current_buildable != null)
            {
                StartCraftBuilding(current_buildable.transform.position); //Use current position
            }
        }

        // 把配方标识、落点和预览朝向一起交给建造路由。
        // pos 为目标世界坐标。
        public void StartCraftBuilding(Vector3 pos)
        {
            if (current_build_data != null && current_buildable != null && current_crafting == null)
            {
                Haven.Framework.Services.SurvivalCommand command = Haven.Framework.Services.SurvivalCommand.Create(
                    Haven.Framework.Services.SurvivalCommandType.Build);
                command.DataId = current_build_data.id;
                command.Position = pos;
                command.Rotation = current_buildable.transform.rotation;
                if (Haven.Gameplay.SurvivalCommandRouting.TrySubmit(character, command))
                    return;

                if (CanCraft(current_build_data, build_pay_slot, true))
                {

                    current_buildable.SetBuildPositionTemporary(pos); //Set to position to test the condition, before applying it
                    if (current_buildable.CheckIfCanBuild())
                    {
                        current_buildable.SetBuildPosition(pos);
                        StartCrafting(current_build_data);
                        character.FaceTorward(pos);
                    }
                }
            }
        }

        //------------ Build Items ----------

        public void BuildItemBuildMode(InventoryData inventory, int slot)
        {
            ItemData idata = inventory.GetItem(slot);
            if (idata != null)
            {
                CraftData cdata = idata.GetBuildData();
                if (cdata != null)
                {
                    CraftBuildMode(cdata);
                    build_pay_slot = new InventorySlot(inventory, slot);
                }
            }
        }

        public void BuildItem(InventoryData inventory, int slot)
        {
            InventoryItemData invdata = inventory?.GetInventoryItem(slot);
            ItemData idata = ItemData.Get(invdata?.item_id);
            if (invdata == null || idata == null)
                return;

            CraftData data = null;
            if (idata.construction_data != null)
                data = idata.construction_data;
            else if (idata.plant_data != null)
                data = idata.plant_data;
            else if (idata.character_data != null)
                data = idata.character_data;

            if (data != null && CanCraft(data, true))
            {
                inventory.RemoveItemAt(slot, 1);

                Craftable craftable = CraftCraftable(data, true);
                if (craftable != null && craftable is Construction)
                {
                    Construction construction = (Construction)craftable;
                    BuiltConstructionData constru = PlayerData.Get().GetConstructed(construction.GetUID());
                    if (idata.HasDurability())
                        constru.durability = invdata.durability; //Save durability
                }

                TheAudio.Get().PlaySFX("craft", idata.craft_sound);
                PlayerUI.Get(character.player_id)?.CancelSelection();
            }
        }

        //----- Craft in Build mode -----

        public void CraftBuildMode(CraftData data)
        {
            if (data is PlantData)
                CraftPlantBuildMode((PlantData)data, 0);
            if (data is ConstructionData)
                CraftConstructionBuildMode((ConstructionData)data);
            if (data is CharacterData)
                CraftCharacterBuildMode((CharacterData)data);
        }

        public void CraftPlantBuildMode(PlantData plant, int stage)
        {
            CancelCrafting();

            Plant aplant = Plant.CreateBuildMode(plant, transform.position, stage);
            current_buildable = aplant.GetBuildable();
            current_buildable.StartBuild(character);
            current_build_data = plant;
            build_pay_slot = null;
            clicked_build = false;
            build_timer = 0f;
        }

        public void CraftConstructionBuildMode(ConstructionData item)
        {
            CancelCrafting();

            Construction construction = Construction.CreateBuildMode(item, transform.position + transform.forward * 1f);
            current_buildable = construction.GetBuildable();
            current_buildable.StartBuild(character);
            current_build_data = item;
            build_pay_slot = null;
            clicked_build = false;
            build_timer = 0f;
        }

        public void CraftCharacterBuildMode(CharacterData item)
        {
            CancelCrafting();

            Character acharacter = Character.CreateBuildMode(item, transform.position + transform.forward * 1f);
            current_buildable = acharacter.GetBuildable();
            if (current_buildable != null)
                current_buildable.StartBuild(character);
            current_build_data = item;
            build_pay_slot = null;
            clicked_build = false;
            build_timer = 0f;
        }

        //----- Cancel and confirm -----

        public void CancelCrafting()
        {
            current_crafting = null;
            if (craft_progress != null)
                Destroy(craft_progress);
            CancelBuilding();
        }

        public void CancelBuilding()
        {
            if (current_buildable != null)
            {
                Destroy(current_buildable.gameObject);
                current_buildable = null;
                current_build_data = null;
                build_pay_slot = null;
                clicked_build = false;
            }
        }

        //Order to move to and build there
        // 提交后撤销本地预览，避免再次触发原地建造。
        // pos 为目标世界坐标。
        public void BuildMoveAt(Vector3 pos)
        {
            if (current_build_data != null)
            {
                Haven.Framework.Services.SurvivalCommand command = Haven.Framework.Services.SurvivalCommand.Create(
                    Haven.Framework.Services.SurvivalCommandType.Build);
                command.DataId = current_build_data.id;
                command.Position = pos;
                command.Rotation = current_buildable != null ? current_buildable.transform.rotation : Quaternion.identity;
                // 网络端已接收建造意图，此处只撤销预览，实际消耗等快照确认。
                if (Haven.Gameplay.SurvivalCommandRouting.TrySubmit(character, command))
                {
                    CancelBuilding();
                    return;
                }
            }

            bool in_range = character.interact_type == PlayerInteractBehavior.MoveAndInteract || IsInBuildRange();
            if (!in_range)
                return;

            if (!clicked_build && current_buildable != null)
            {
                current_buildable.SetBuildPositionTemporary(pos); //Set build position before checkifcanbuild

                bool can_build = current_buildable.CheckIfCanBuild();
                if (can_build)
                {
                    current_buildable.SetBuildPosition(pos);
                    clicked_build = true; //Give command to build
                    character.MoveTo(pos);
                }
            }
        }

        //----- Crafting Completion -----

        //End of the craft timer
        public void CompleteCrafting()
        {
            if (current_crafting != null)
            {
                if (current_buildable != null)
                    CompleteBuilding(current_buildable.transform.position);
                else
                    CraftCraftable(current_crafting);
                current_crafting = null;
            }
        }

        //Craft immediately
        public Craftable CraftCraftable(CraftData data, bool skip_cost = false)
        {
            ItemData item = data.GetItem();
            ConstructionData construct = data.GetConstruction();
            PlantData plant = data.GetPlant();
            CharacterData character = data.GetCharacter();

            if (item != null)
                return CraftItem(item, skip_cost);
            else if (construct != null)
                return CraftConstruction(construct, skip_cost);
            else if (plant != null)
                return CraftPlant(plant, 0, skip_cost);
            else if (character != null)
                return CraftCharacter(character, skip_cost);
            return null;
        }

        public Item CraftItem(ItemData item, bool skip_cost = false)
        {
            if (CanCraft(item, skip_cost))
            {
                if (!skip_cost)
                    PayCraftingCost(item);

                Item ritem = null;
                if (character.Inventory.CanTakeItem(item, item.craft_quantity))
                    character.Inventory.GainItem(item, item.craft_quantity);
                else
                    ritem = Item.Create(item, transform.position, item.craft_quantity);

                character.SaveData.AddCraftCount(item.id);
                character.Attributes.GainXP(item.craft_xp_type, item.craft_xp);

                if (onCraft != null)
                    onCraft.Invoke(item);

                return ritem;
            }
            return null;
        }

        public Character CraftCharacter(CharacterData character, bool skip_cost = false)
        {
            if (CanCraft(character, skip_cost))
            {
                if (!skip_cost)
                    PayCraftingCost(character);

                Vector3 pos = transform.position + transform.forward * 0.8f;
                Character acharacter = Character.Create(character, pos);

                this.character.SaveData.AddCraftCount(character.id);
                this.character.Attributes.GainXP(character.craft_xp_type, character.craft_xp);

                if (onCraft != null)
                    onCraft.Invoke(character);

                return acharacter;
            }
            return null;
        }

        public Plant CraftPlant(PlantData plant, int stage, bool skip_cost = false)
        {
            if (CanCraft(plant, skip_cost))
            {
                if (!skip_cost)
                    PayCraftingCost(plant);

                Vector3 pos = transform.position + transform.forward * 0.4f;
                Plant aplant = Plant.Create(plant, pos, stage);

                character.SaveData.AddCraftCount(plant.id);
                character.Attributes.GainXP(plant.craft_xp_type, plant.craft_xp);

                if (onCraft != null)
                    onCraft.Invoke(plant);

                return aplant;
            }
            return null;
        }

        public Construction CraftConstruction(ConstructionData construct, bool skip_cost = false)
        {
            if (CanCraft(construct, skip_cost))
            {
                if(!skip_cost)
                    PayCraftingCost(construct);

                Vector3 pos = transform.position + transform.forward * 1f;
                Construction aconstruct = Construction.Create(construct, pos);

                character.SaveData.AddCraftCount(construct.id);
                character.Attributes.GainXP(construct.craft_xp_type, construct.craft_xp);

                if (onCraft != null)
                    onCraft.Invoke(construct);

                return aconstruct;
            }
            return null;
        }

        public void CompleteBuilding()
        {
            if (current_buildable != null)
            {
                CompleteBuilding(current_buildable.transform.position);
            }
        }

        public void CompleteBuilding(Vector3 pos)
        {
            CraftData item = current_crafting;
            if (item != null && current_buildable != null && CanCraft(item, build_pay_slot, true))
            {
                current_buildable.SetBuildPositionTemporary(pos); //Set to position to test the condition, before applying it

                if (current_buildable.CheckIfCanBuild())
                {
                    current_buildable.SetBuildPosition(pos);

                    character.FaceTorward(pos);

                    PayCraftingCost(item, build_pay_slot);

                    Buildable buildable = current_buildable;
                    buildable.FinishBuild();

                    character.SaveData.AddCraftCount(item.id);
                    character.Attributes.GainXP(item.craft_xp_type, item.craft_xp);

                    current_buildable = null;
                    current_build_data = null;
                    clicked_build = false;
                    character.StopAutoMove();

                    PlayerUI.Get(character.player_id)?.CancelSelection();
                    TheAudio.Get().PlaySFX("craft", buildable.build_audio);

                    if (onBuild != null)
                        onBuild.Invoke(buildable);

                    character.TriggerBusy(1f);
                }
            }
        }

        //---- Values and getters

        public void LearnCraft(string craft_id)
        {
            character.SaveData.UnlockID(craft_id);
        }

        public bool HasLearnt(string craft_id)
        {
            return character.SaveData.IsIDUnlocked(craft_id);
        }

        public int CountTotalCrafted(CraftData craftable)
        {
            if(craftable != null)
                return character.SaveData.GetCraftCount(craftable.id);
            return 0;
        }

        public void ResetCraftCount(CraftData craftable)
        {
            if (craftable != null)
                character.SaveData.ResetCraftCount(craftable.id);
        }

        public void ResetCraftCount()
        {
            character.SaveData.ResetCraftCount();
        }

        //Did it click to order to build
        public bool ClickedBuild()
        {
            return clicked_build;
        }

        public bool CanBuild()
        {
            return current_buildable != null && current_buildable.IsBuilding() && build_timer > 0.5f;
        }

        public bool IsInBuildRange()
        {
            if (current_buildable == null)
                return false;
            Vector3 dist = (character.GetInteractCenter() - current_buildable.transform.position);
            return dist.magnitude < current_buildable.GetBuildRange(character);
        }

        public bool IsBuildMode()
        {
            return current_buildable != null && current_buildable.IsBuilding();
        }

        public bool IsCrafting()
        {
            return current_crafting != null;
        }

        public float GetCraftProgress()
        {
            if (current_crafting != null && current_crafting.craft_duration > 0.01f)
                return craft_timer / current_crafting.craft_duration;
            return 0f;
        }

        public Buildable GetCurrentBuildable()
        {
            return current_buildable; //Can be null if not in build mode
        }

        public CraftData GetCurrentCrafting()
        {
            return current_crafting;
        }

        public PlayerCharacter GetCharacter()
        {
            return character;
        }

        public CraftStation GetCraftStation()
        {
            CraftStation station = CraftStation.GetNearestInRange(transform.position);
            return station;
        }

        public List<GroupData> GetCraftGroups()
        {
            CraftStation station = CraftStation.GetNearestInRange(transform.position);
            if (station != null)
                return new List<GroupData>(station.craft_groups);
            else
                return new List<GroupData>(craft_groups);
        }
    }
}
