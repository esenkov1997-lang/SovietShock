using UnityEngine;

namespace Triggers
{
	// Зацикленный фоновый звук помещения: плавно нарастает, когда игрок вошёл в зону, и плавно затухает, когда
	// вышел. Держи на объекте с PlayerTrigger (Mode = Repeatable, Cooldown = 0). Клип назначается в AudioSource.
	// Для разовых звуков (скрип, удар) — SoundTriggerAction.
	//
	// От триггера нужен только Enter. Выход определяется по положению коллайдера игрока, а не по OnTriggerExit:
	// на время карабканья и фокуса на терминале CharacterController выключается, и Unity не присылает Exit,
	// если игрок оказался снаружи, — звук остался бы играть навсегда.
	public class AmbienceTriggerAction : TriggerAction
	{
		[Tooltip("AudioSource с клипом эмбиента. Пусто — AudioSource с этого же объекта. Его Volume, Loop и Play On Awake управляются отсюда")]
		[SerializeField] private AudioSource source;
		[Tooltip("Громкость, до которой звук нарастает, пока игрок внутри")]
		[Range(0f, 1f)]
		[SerializeField] private float volume = 1f;

		[Header("Fade")]
		[Tooltip("За сколько секунд звук нарастает от тишины до полной громкости (0 — сразу)")]
		[Min(0f)]
		[SerializeField] private float fadeInTime = 2f;
		[Tooltip("За сколько секунд звук затухает от полной громкости до тишины (0 — сразу)")]
		[Min(0f)]
		[SerializeField] private float fadeOutTime = 2f;

		private Collider _zone;
		private Collider _occupant; // коллайдер игрока, пока он внутри; null — зона пуста
		private float _level;       // 0 — тишина, 1 — полная громкость

		protected override void Awake()
		{
			base.Awake();

			if (Trigger != null) _zone = Trigger.GetComponent<Collider>();
			if (source == null) source = GetComponent<AudioSource>();
			if (source == null)
			{
				Debug.LogError($"{nameof(AmbienceTriggerAction)} на {name}: не найден AudioSource — добавь его на объект или назначь Source", this);
				enabled = false;
				return;
			}

			source.playOnAwake = false;
			source.loop = true;
			source.volume = 0f;
			source.Stop();
		}

		protected override void OnEnter(Collider other) => _occupant = other;

		private void Update()
		{
			if (_occupant != null && HasLeft(_occupant)) _occupant = null;

			bool inside = _occupant != null;
			float fadeTime = inside ? fadeInTime : fadeOutTime;
			float step = fadeTime > 0f ? Time.deltaTime / fadeTime : 1f;
			_level = Mathf.MoveTowards(_level, inside ? 1f : 0f, step);
			source.volume = volume * _level;

			// в тишине ставим на паузу, а не Stop — при возвращении эмбиент продолжится, а не начнётся сначала
			if (_level > 0f)
			{
				if (!source.isPlaying && !AudioListener.pause) source.Play();
			}
			else if (source.isPlaying)
			{
				source.Pause();
			}
		}

		private bool HasLeft(Collider occupant)
		{
			// коллайдер временно выключен (карабканье, терминал) — его bounds пустые, ждём включения
			if (!occupant.enabled || !occupant.gameObject.activeInHierarchy) return false;

			Bounds bounds = occupant.bounds;
			return !bounds.Contains(_zone.ClosestPoint(bounds.center));
		}
	}
}
