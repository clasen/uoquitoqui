using System;
using NUnit.Framework;
using UnityEngine;

namespace Uoquitoqui.Voice.Tests
{
    public sealed class VoiceRoomTests
    {
        private const string NicknameKey = "uoquitoqui.nickname";
        private string _previous;
        private VoiceRoom _voice;

        [SetUp]
        public void SetUp()
        {
            _previous = PlayerPrefs.HasKey(NicknameKey) ? PlayerPrefs.GetString(NicknameKey) : null;
            _voice = new GameObject().AddComponent<VoiceRoom>();
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_voice.gameObject);
            if (_previous == null) PlayerPrefs.DeleteKey(NicknameKey);
            else PlayerPrefs.SetString(NicknameKey, _previous);
        }

        [Test]
        public void InvalidNicknameDoesNotReplaceTheLastValidName()
        {
            var name = new string('a', 32);
            _voice.Nickname = $" {name} ";
            Assert.Throws<ArgumentException>(() => _voice.Nickname = name + "b");
            Assert.That(_voice.Nickname, Is.EqualTo(name));
        }

        [Test]
        public void InvalidSavedNicknameFailsBeforeOpeningTheMicrophone()
        {
            PlayerPrefs.SetString(NicknameKey, new string('a', 33));
            string failure = null;
            _voice.Failed += reason => failure = reason;
            _voice.Join("room");
            Assert.That(failure, Does.Contain("Nickname"));
            Assert.That(_voice.InRoom, Is.False);
        }
    }
}
