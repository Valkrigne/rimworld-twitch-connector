Feature: Chat and notices reach mods in a running game

  Background:
    Given the save "twitch-connector-colony" is loaded
    And the Twitch connection is simulated

  Scenario: a chat message raises MessageReceived
    When "alice" posts "hello there" in chat
    Then the events raised were "chat:alice:hello there"
    And everything was delivered on the main thread

  Scenario: a sub raises UserNoticeReceived, not MessageReceived
    When "bob" sends a resub notice
    Then the events raised were "notice:bob:resub"

  Scenario: a cheer is chat with bits
    When "carol" cheers 100 bits in chat
    Then the events raised were "chat:carol:Cheer100"

  Scenario: chat and notices arriving together keep their order
    When this arrives at once: "alice: first | bob sub | carol: second | dave raid | alice: third"
    Then the events raised were "chat:alice:first, notice:bob:sub, chat:carol:second, notice:dave:raid, chat:alice:third"
    And everything was delivered on the main thread
