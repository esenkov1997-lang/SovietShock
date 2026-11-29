using Sound;
using UnityEngine;

namespace Interactables
{
	// Все звуки интерфейса терминала в одном ассете — как SurfaceSoundSet у поверхностей. Создаётся через
	// Assets/Create/Audio/Terminal Sound Set и назначается в TerminalAudio. Один ассет можно отдать всем
	// терминалам одного вида (звук меняется в одном месте), а другому виду терминалов — свой ассет.
	[CreateAssetMenu(fileName = "TerminalSoundSet", menuName = "Audio/Terminal Sound Set")]
	public class TerminalSoundSet : ScriptableObject
	{
		[Header("Навигация")]
		[Tooltip("Перемещение выделения стрелками: окна меню, список писем, переключение колонок")]
		public RandomSound navigate = new RandomSound { pitchRange = new Vector2(0.93f, 1.07f) };
		[Tooltip("Enter — открыть модуль (окно меню)")]
		public RandomSound confirm = new RandomSound();
		[Tooltip("Escape — шаг назад внутри терминала (из модуля в меню, из переписки в список)")]
		public RandomSound back = new RandomSound();

		[Header("Вход / выход")]
		[Tooltip("Игрок начал работать с терминалом")]
		public RandomSound enter = new RandomSound { pitchRange = new Vector2(0.98f, 1.02f) };
		[Tooltip("Игрок вышел из терминала")]
		public RandomSound exit = new RandomSound { pitchRange = new Vector2(0.98f, 1.02f) };

		[Header("Пароль")]
		[Tooltip("Нажатие клавиши при вводе пароля (ввод и стирание символа)")]
		public RandomSound typing = new RandomSound { pitchRange = new Vector2(0.9f, 1.1f) };
		[Tooltip("Верный пароль")]
		public RandomSound accessGranted = new RandomSound { pitchRange = Vector2.one };
		[Tooltip("Неверный пароль")]
		public RandomSound accessDenied = new RandomSound { pitchRange = new Vector2(0.97f, 1.03f) };
	}
}
