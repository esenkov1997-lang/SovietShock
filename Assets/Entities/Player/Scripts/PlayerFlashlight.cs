using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player
{
	// Фонарь игрока: вкл/выкл по действию Player/Flashlight (по умолчанию средняя кнопка мыши).
	// Вешается на объект Flashlight (дочерний камеры в PlayerCapsule) — рядом со Spot Light или над ним.
	//
	// Яркость берётся из самого Light: настраивайте Intensity, Range, куки прямо на компоненте Light, скрипт её не
	// перезаписывает, пока фонарь горит. Он меняет яркость только во время включения/выключения (кривые ниже)
	// и выключает компонент Light, когда фонарь погашен — выключенный свет ничего не стоит.
	public class PlayerFlashlight : MonoBehaviour
	{
		[Tooltip("Действие переключения (StarterAssets → Player/Flashlight)")]
		[SerializeField] private InputActionReference toggleAction;
		[Tooltip("Свет фонаря. Пусто — ищется на этом объекте и среди дочерних")]
		[SerializeField] private Light targetLight;
		[Tooltip("Фонарь горит сразу при появлении игрока")]
		[SerializeField] private bool startOn;

		[Header("Switch On")]
		[Tooltip("Сколько длится включение, сек. 0 — мгновенно")]
		[Min(0f)]
		[SerializeField] private float switchOnDuration = 0.08f;
		[Tooltip("Яркость при включении: X — время 0..1 (доля Switch On Duration), Y — множитель Intensity. " +
			"Зубцы на кривой = мерцание лампы при включении. Конец кривой должен быть 1")]
		[SerializeField] private AnimationCurve switchOnCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

		[Header("Switch Off")]
		[Tooltip("Сколько длится выключение, сек. 0 — мгновенно (как у обычного фонаря)")]
		[Min(0f)]
		[SerializeField] private float switchOffDuration = 0f;
		[Tooltip("Яркость при выключении: X — время 0..1, Y — множитель Intensity (от 1 к 0)")]
		[SerializeField] private AnimationCurve switchOffCurve = AnimationCurve.Linear(0f, 1f, 1f, 0f);

		[Header("Sound")]
		[Tooltip("Источник звука щелчка. Пусто — ищется на этом объекте; нет — звука не будет")]
		[SerializeField] private AudioSource audioSource;
		[SerializeField] private AudioClip switchOnClip;
		[SerializeField] private AudioClip switchOffClip;
		[Range(0f, 1f)]
		[SerializeField] private float clipVolume = 1f;

		// true — фонарь включён (или включается)
		public bool IsOn { get; private set; }
		public event Action<bool> Switched;

		// Intensity из компонента Light — то, что настроено в инспекторе
		private float _baseIntensity;
		// идёт переход вкл/выкл; < 0 — перехода нет
		private float _transitionTime = -1f;

		private void Awake()
		{
			if (targetLight == null) targetLight = GetComponentInChildren<Light>(true);
			if (audioSource == null) audioSource = GetComponent<AudioSource>();

			if (targetLight == null)
			{
				Debug.LogError($"{nameof(PlayerFlashlight)} на {name}: не найден Light", this);
				enabled = false;
				return;
			}
			if (toggleAction == null) Debug.LogError($"{nameof(PlayerFlashlight)} на {name}: не назначено действие Toggle Action", this);

			_baseIntensity = targetLight.intensity;
			IsOn = startOn;
			targetLight.enabled = startOn;
		}

		private void OnDisable()
		{
			// компонент выключили посреди перехода — вернуть Light настроенную яркость
			if (_transitionTime >= 0f) FinishTransition();
		}

		private void Update()
		{
			if (toggleAction != null && toggleAction.action.WasPressedThisFrame()) Toggle();

			if (_transitionTime >= 0f) TickTransition();
		}

		public void Toggle() => SetOn(!IsOn);

		public void SetOn(bool on)
		{
			if (on == IsOn) return;

			// фонарь горел ровно — запоминаем яркость, вдруг её поменяли в инспекторе (в том числе в Play Mode)
			if (_transitionTime < 0f && IsOn) _baseIntensity = targetLight.intensity;

			IsOn = on;
			PlayClip(on ? switchOnClip : switchOffClip);

			float duration = on ? switchOnDuration : switchOffDuration;
			if (duration > 0f)
			{
				_transitionTime = 0f;
				targetLight.enabled = true;
				ApplyCurve(0f);
			}
			else
			{
				FinishTransition();
			}

			Switched?.Invoke(on);
		}

		private void TickTransition()
		{
			float duration = IsOn ? switchOnDuration : switchOffDuration;
			_transitionTime += Time.deltaTime;
			float t = duration > 0f ? _transitionTime / duration : 1f;

			if (t >= 1f) FinishTransition();
			else ApplyCurve(t);
		}

		private void ApplyCurve(float t)
		{
			AnimationCurve curve = IsOn ? switchOnCurve : switchOffCurve;
			targetLight.intensity = _baseIntensity * Mathf.Max(0f, curve.Evaluate(t));
		}

		// переход закончен: яркость ровно как в инспекторе, выключенный свет — выключен
		private void FinishTransition()
		{
			_transitionTime = -1f;
			targetLight.intensity = _baseIntensity;
			targetLight.enabled = IsOn;
		}

		private void PlayClip(AudioClip clip)
		{
			if (clip != null && audioSource != null) audioSource.PlayOneShot(clip, clipVolume);
		}
	}
}
