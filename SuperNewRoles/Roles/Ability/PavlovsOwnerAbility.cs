using AmongUs.GameOptions;
using SuperNewRoles.Modules;
using SuperNewRoles.Roles.Neutral;
using UnityEngine;

namespace SuperNewRoles.Roles.Ability;

public record PavlovsOwnerData(
    float sidekickCooldown,
    int maxSidekickCount,
    bool suicideOnImpostorSidekick
);

public class PavlovsOwnerAbility : AbilityBase
{
    private readonly PavlovsOwnerData _data;
    private int _sidekickCount;
    private CustomSidekickButtonAbility _sidekickAbility;
    private KnowOtherAbility _knowOtherAbility;
    private PavlovsDogAbility dogAbility;

    public PavlovsOwnerAbility(PavlovsOwnerData data)
    {
        _data = data;
        _sidekickCount = 0;
    }

    public override void AttachToAlls()
    {
        base.AttachToAlls();
        var player = Player.Player;

        _sidekickAbility = CreateSidekickAbility(player);
        _knowOtherAbility = new KnowOtherAbility(
            p => p.IsPavlovsTeam(),
            () => true
        );

        ExPlayerControl exPlayer = Player;
        AbilityParentAbility parentAbility = new(this);
        exPlayer.AttachAbility(_sidekickAbility, parentAbility);
        exPlayer.AttachAbility(_knowOtherAbility, parentAbility);
        var arrowTargets = new ExPlayerControl[1];
        exPlayer.AttachAbility(new PlayerArrowsAbility(
            () =>
            {
                arrowTargets[0] = GetLivingDog();
                return arrowTargets;
            },
            _ => PavlovsDog.Instance.RoleColor,
            forceShowWhenNear: true
        ), parentAbility);
    }

    private CustomSidekickButtonAbility CreateSidekickAbility(PlayerControl player)
    {
        return new CustomSidekickButtonAbility(new(
            _ => CanCreateSidekick(player),
            () => _data.sidekickCooldown,
            () => RoleId.PavlovsDog,
            () => RoleTypes.Crewmate,
            AssetManager.GetAsset<Sprite>("PavlovsownerCreatedogButton.png"),
            ModTranslation.GetString("PavlovsDogButtonText"),
            isTargetable: x => !x.IsPavlovsTeam(),
            sidekickCount: () => _data.maxSidekickCount > 0 ? _data.maxSidekickCount - _sidekickCount : 0,
            sidekickSuccess: (player) => !_data.suicideOnImpostorSidekick || !player.IsImpostor(),
            onSidekickCreated: (p) => OnSidekickCreated(player, p),
            showSidekickLimitText: () => _data.maxSidekickCount > 0
        ));
    }

    private bool CanCreateSidekick(ExPlayerControl player)
    {
        return player.IsAlive() && HasRemainingDogCount() && GetLivingDog() == null;
    }

    private void OnSidekickCreated(ExPlayerControl owner, ExPlayerControl sidekick)
    {
        _sidekickCount++;
        if (_data.suicideOnImpostorSidekick && sidekick.IsImpostor())
        {
            owner.RpcCustomDeath(CustomDeathType.Suicide);
        }
        else
        {
            RpcSetDogAbility(this, sidekick.GetAbility<PavlovsDogAbility>(), _sidekickCount);
        }
    }

    private ExPlayerControl GetLivingDog()
    {
        var dog = dogAbility?.Player;
        // 役職変更後に以前の犬や他のオーナーの犬を追跡しない。
        return dog != null && dog.Player != null && dog.IsAlive() &&
            dogAbility.ownerAbility == this && dog.GetAbility<PavlovsDogAbility>() == dogAbility
            ? dog : null;
    }

    [CustomRPC]
    public static void RpcSetDogAbility(PavlovsOwnerAbility owner, PavlovsDogAbility dog, int sidekickCount)
    {
        if (owner == null || dog == null) return;
        owner.dogAbility = dog;
        dog.SetOwnerAbility(owner);
        owner._sidekickCount = sidekickCount;
    }
    public bool HasRemainingDogCount()
    {
        return _data.maxSidekickCount <= 0 || _sidekickCount < _data.maxSidekickCount;
    }
}
