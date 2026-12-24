using System.Collections.ObjectModel;

namespace Hisa.App;

public sealed partial class MainWindowViewModel
{
    internal readonly record struct CharacterCardState(
        int CharacterId, string Name, string LastLocation, string LastUpdated, bool IsEnabled, int Priority);

    // The cards of the Characters window. Cards are kept per character, so a system change only updates
    // their text and never loads a portrait again. Portraits load once the window has been opened.
    internal sealed class CharacterCardList
    {
        private readonly Dictionary<int, CharacterTrackingCardViewModel> _cardsById = new();
        private bool _portraitsWanted;

        public ObservableCollection<CharacterTrackingCardViewModel> All { get; } = [];
        public ObservableCollection<CharacterTrackingCardViewModel> Enabled { get; } = [];
        public ObservableCollection<CharacterTrackingCardViewModel> Disabled { get; } = [];

        public void Update(IReadOnlyList<CharacterCardState> states)
        {
            var cards = new List<CharacterTrackingCardViewModel>(states.Count);
            foreach (var state in states)
            {
                if (!_cardsById.TryGetValue(state.CharacterId, out var card))
                {
                    _cardsById[state.CharacterId] = card = new CharacterTrackingCardViewModel { CharacterId = state.CharacterId };
                }

                card.Name = state.Name;
                card.LastLocation = state.LastLocation;
                card.LastUpdated = state.LastUpdated;
                card.IsEnabled = state.IsEnabled;
                card.Priority = state.Priority;
                cards.Add(card);
            }

            if (_cardsById.Count > cards.Count)
            {
                var known = cards.Select(card => card.CharacterId).ToHashSet();
                foreach (var id in _cardsById.Keys.Where(id => !known.Contains(id)).ToList())
                {
                    _cardsById.Remove(id);
                }
            }

            Replace(All, cards);
            Replace(Enabled, cards.Where(card => card.IsEnabled).ToList());
            Replace(Disabled, cards.Where(card => !card.IsEnabled).ToList());
            if (_portraitsWanted)
            {
                LoadPortraits();
            }
        }

        public void SetPortraitsWanted(bool wanted)
        {
            _portraitsWanted = wanted;
            if (wanted)
            {
                LoadPortraits();
            }
        }

        private void LoadPortraits()
        {
            foreach (var card in All)
            {
                _ = card.EnsurePortraitLoadedAsync();
            }
        }

        private static void Replace(
            ObservableCollection<CharacterTrackingCardViewModel> target, List<CharacterTrackingCardViewModel> cards)
        {
            if (target.SequenceEqual(cards))
            {
                return;
            }

            target.Clear();
            foreach (var card in cards)
            {
                target.Add(card);
            }
        }
    }

    internal void SetCharacterPortraitsWanted(bool wanted) => _characterCards.SetPortraitsWanted(wanted);
}
