using Sound;
using UnityEngine;

namespace Triggers
{
	// Проигрывает звук, когда сработал BaseTrigger (обычно PlayerTrigger на этом же объекте): скрип, грохот
	// за стеной и т.п. Один раз или с повторами — настраивается в самом триггере (Mode / Cooldown).
	// Звук идёт из AudioSource, поэтому источник можно вынести в другое место, отдельно от зоны триггера.
	public class SoundTriggerAction : TriggerAction
	{
		// два голоса: повторное срабатывание не меняет pitch ещё не доигравшего звука
		private const int VoiceCount = 2;

		[Tooltip("Откуда идёт звук (2D/3D, затухание, микшер берутся отсюда). Пусто — AudioSource с этого же объекта")]
		[SerializeField] private AudioSource source;
		[SerializeField] private RandomSound sound = new RandomSound { pitchRange = Vector2.one };

		private SoundVoices _voices;

		protected override void Awake()
		{
			base.Awake();

			if (source == null) source = GetComponent<AudioSource>();
			if (source == null)
			{
				Debug.LogError($"{nameof(SoundTriggerAction)} на {name}: не найден AudioSource — добавь его на объект или назначь Source", this);
				return;
			}

			_voices = new SoundVoices(source, VoiceCount);
		}

		protected override void Execute(Collider other) => _voices?.Play(sound);
	}
}
