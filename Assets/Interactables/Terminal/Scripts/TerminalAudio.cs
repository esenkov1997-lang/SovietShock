using Sound;
using UnityEngine;

namespace Interactables
{
	// Звуки интерфейса терминала. Вешается на КОРЕНЬ префаба терминала (рядом с TerminalInstance) вместе с
	// AudioSource — звук идёт из самого терминала в мире. TerminalMainController и модули (TerminalApp)
	// находят этот компонент сами (GetComponentInParent) и вызывают нужный звук — вручную связывать не нужно.
	//
	// Сами клипы лежат в ассете TerminalSoundSet (Assets/Create/Audio/Terminal Sound Set) — как у поверхностей.
	// AudioSource на объекте служит ШАБЛОНОМ: на старте из него делается несколько копий (Voices, см. SoundVoices),
	// и звуки играют по очереди из разных копий.
	[DisallowMultipleComponent]
	[RequireComponent(typeof(AudioSource))]
	public class TerminalAudio : MonoBehaviour
	{
		[Tooltip("Набор звуков терминала. Пусто — терминал беззвучный")]
		[SerializeField] private TerminalSoundSet sounds;

		[Header("Voices")]
		[Tooltip("Сколько звуков могут звучать одновременно, не мешая pitch друг другу")]
		[Range(1, 8)]
		[SerializeField] private int voices = 4;

		private SoundVoices _voices;

		public void PlayNavigate() => Play(sounds != null ? sounds.navigate : null);
		public void PlayConfirm() => Play(sounds != null ? sounds.confirm : null);
		public void PlayBack() => Play(sounds != null ? sounds.back : null);
		public void PlayEnter() => Play(sounds != null ? sounds.enter : null);
		public void PlayExit() => Play(sounds != null ? sounds.exit : null);
		public void PlayTyping() => Play(sounds != null ? sounds.typing : null);
		public void PlayAccessGranted() => Play(sounds != null ? sounds.accessGranted : null);
		public void PlayAccessDenied() => Play(sounds != null ? sounds.accessDenied : null);

		private void Awake()
		{
			_voices = new SoundVoices(GetComponent<AudioSource>(), voices);
		}

		private void Play(RandomSound sound)
		{
			if (sound != null) _voices?.Play(sound);
		}
	}
}
