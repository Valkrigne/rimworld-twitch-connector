Feature: Mods send chat through the bot account

  Background:
    Given the save "twitch-connector-colony" is loaded
    And the Twitch connection is simulated

  Scenario: the simulated connection is a connected bot account
    Then the connection is simulated as "testbot" in "testchannel"

  Scenario: a message is sent as it is
    When a mod sends "A new colonist has landed!"
    Then the channel got "A new colonist has landed!"

  Scenario: line breaks become spaces
    When a mod sends "line one\nline two"
    Then the channel got "line one line two"

  Scenario: a message longer than Twitch allows is cut to 500 characters
    When a mod sends a 600-character message
    Then the channel got a 500-character message

  Scenario: blank messages aren't sent
    Then sending "   " is refused
    And nothing was sent

  Scenario: ending the simulation hands back to the player's own connection
    When the simulated connection ends
    Then the connection follows the settings again
