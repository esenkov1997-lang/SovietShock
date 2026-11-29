using UnityEngine;

namespace Lighting
{
	// Свет, который горит, пока эмитит система частиц (например, искры горелки — см. RepairToolData.SparksPrefab).
	// Мост между ParticleSystem и LightEffect: сам следит за ParticleSystem.isEmitting и включает/гасит LightEffect
	// через SetOn, поэтому тому, кто включает частицы (WeaponController), про свет знать не нужно — так же, как
	// со звуком в Sound.ParticleEmissionAudio.
	//
	// Как свет светит (яркость, мерцание, плавное гашение) — целиком в LightEffect на том же объекте.
	// Start On у него стоит выключить, иначе свет мелькнёт в момент появления префаба.
	[RequireComponent(typeof(LightEffect))]
	public class ParticleEmissionLight : MonoBehaviour
	{
		[Tooltip("Система частиц, за эмиссией которой следит свет. Пусто — ищется на этом объекте, детях, затем в корне префаба")]
		[SerializeField] private ParticleSystem particles;

		[Tooltip("Сколько секунд свет ещё горит после того, как искры перестали появляться — пока догорают уже вылетевшие. " +
			"Само плавное гашение — Fade Duration в LightEffect")]
		[Min(0f)]
		[SerializeField] private float offDelay = 0f;

		private LightEffect _light;
		private bool _lit;
		private float _stopTime;

		private void Awake()
		{
			_light = GetComponent<LightEffect>();
			if (particles == null) particles = GetComponentInChildren<ParticleSystem>();
			if (particles == null) particles = transform.root.GetComponentInChildren<ParticleSystem>();
			if (particles == null) Debug.LogWarning($"{nameof(ParticleEmissionLight)} на {name}: не найдена ParticleSystem", this);
		}

		private void Start()
		{
			// после всех Awake (LightEffect выставляет Start On у себя в Awake) — сразу в состояние частиц, без fade
			_lit = IsEmitting();
			_light.SetOn(_lit, instant: true);
		}

		private void Update()
		{
			bool emitting = IsEmitting();
			if (emitting) _stopTime = Time.time + offDelay;

			bool lit = emitting || Time.time < _stopTime;
			if (lit == _lit) return;

			_lit = lit;
			_light.SetOn(lit);
		}

		private bool IsEmitting() => particles != null && particles.isEmitting;
	}
}
