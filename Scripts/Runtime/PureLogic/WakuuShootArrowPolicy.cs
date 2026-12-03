namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 愚者「没有箭」时跳过射击牌的口径（2026-12-02 用户点名 A）—— **纯逻辑**，可在单测里直接跑。
///
/// 背景：所有带 `CardTag.Shoot` 的牌（原版 RainShot / HeavyShot / TrickShot …）在 `OnPlay` 里都是
/// 先 <c>ArrowCmd.TryShootArrow</c>，取不到箭就直接 return —— 牌照样被消耗、能量照样花掉，
/// 攻击与全部附带效果（上易伤/抽牌/回能）**一项都不结算**。而箭并不是"这轮没有就一直没有"：
/// 被打中 3 次的敌人会拔箭还手、敌人死亡也会拔箭 ⇒ 同一回合内箭可能回来。
/// 所以判据必须是"**此刻**没有可用箭"，并且每次取候选集时重算，不能记在本回合的名单里。
///
/// ⚠ 与 <c>HasHostedPlayableCards</c> 共用同一份判据（r429 教训：任何"可出牌"过滤必须所有消费点同源，
/// 否则"大脑不打 / 收口说还有牌"会互相打架 ⇒ 回合收不了、看门狗空转）。
/// 认不出机制时（第三方卡没打 Shoot 标签、箭 API 读不到）**一律照常打**，不做猜测。
/// </summary>
internal static class WakuuShootArrowPolicy
{
    /// <summary>
    /// 这张牌是不是"射击牌 + 此刻没有可用箭" ⇒ 打出去只会白扔一张牌和它的费用。
    /// </summary>
    /// <param name="isShootCard">卡牌带 <c>CardTag.Shoot</c>（原版射击牌都会带；生成射击牌的牌不带）。</param>
    /// <param name="hasAnyArrow">该席位此刻还有可用箭（<c>ArrowCmd.PlayerHasAnyArrows</c>）。</param>
    public static bool ShouldSkipForNoArrow(bool isShootCard, bool hasAnyArrow)
    {
        return isShootCard && !hasAnyArrow;
    }
}
