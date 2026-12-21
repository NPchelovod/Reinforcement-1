using System.Linq;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private void PlanPileComments()
        {
            int typeRule = System.Array.IndexOf(SortRules, SortCodeEnum.SortTypePile);
            int countRule = System.Array.IndexOf(SortRules, SortCodeEnum.SortCountPiles);
            bool byCount = typeRule < 0 || (countRule >= 0 && countRule < typeRule);
            int comment = 0;
            foreach (var type in AllPiles.GroupBy(pile => pile.TypePile)
                .OrderByDescending(group => byCount ? group.Count() : 0).ThenBy(group => group.Key))
            {
                foreach (var level in type.GroupBy(pile => pile.Zs)
                    .OrderByDescending(group => byCount ? group.Count() : 0).ThenBy(group => group.Key))
                {
                    foreach (var pile in level)
                    {
                        pile.CommentaryNum = comment;
                        pile.Commentary = comment.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    comment++;
                }
            }
        }
    }
}
